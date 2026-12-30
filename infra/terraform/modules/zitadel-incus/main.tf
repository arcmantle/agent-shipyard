# A standalone shared Zitadel OIDC broker on an Incus server, backed by an existing PostgreSQL 16 server.
# Every step runs through the Incus API, so Terraform needs no route to the instance network.

locals {
  # Incus names an OCI image <remote>:<repository>, so the registry host moves into the provider remote.
  zitadel_image         = "${var.registry_remote}:${replace(var.zitadel_image, "/^[^/]+//", "")}"
  database_client_image = "${var.database_client_registry_remote}:${replace(var.database_client_image, "/^[^/]+//", "")}"

  port = 8080

  public_scheme      = var.external_secure ? "https" : "http"
  default_port       = var.external_secure ? 443 : 80
  public_port_suffix = var.external_port == local.default_port ? "" : ":${var.external_port}"
  issuer_url         = "${local.public_scheme}://${var.public_domain}${local.public_port_suffix}"

  masterkey              = var.masterkey != null ? var.masterkey : random_password.masterkey[0].result
  initial_admin_password = var.initial_admin_password != null ? var.initial_admin_password : random_password.initial_admin[0].result

  database = {
    name     = var.database_name
    username = var.database_username
  }

  # Zitadel runs behind an external HTTPS reverse proxy (TLS mode external) and listens on plain HTTP/2 (h2c) on the private bridge.
  # The database admin fields use the scoped non-superuser owner role created by the database helper, so the PostgreSQL superuser password never enters the Zitadel container.
  zitadel_environment = {
    ZITADEL_PORT           = tostring(local.port)
    ZITADEL_EXTERNALDOMAIN = var.public_domain
    ZITADEL_EXTERNALPORT   = tostring(var.external_port)
    ZITADEL_EXTERNALSECURE = tostring(var.external_secure)
    ZITADEL_TLS_ENABLED    = "false"
    ZITADEL_MASTERKEY      = local.masterkey

    ZITADEL_DATABASE_POSTGRES_HOST                   = var.database_host
    ZITADEL_DATABASE_POSTGRES_PORT                   = tostring(var.database_port)
    ZITADEL_DATABASE_POSTGRES_DATABASE               = var.database_name
    ZITADEL_DATABASE_POSTGRES_USER_USERNAME          = var.database_username
    ZITADEL_DATABASE_POSTGRES_USER_PASSWORD          = random_password.database.result
    ZITADEL_DATABASE_POSTGRES_USER_SSL_MODE          = "disable"
    ZITADEL_DATABASE_POSTGRES_ADMIN_USERNAME         = var.database_username
    ZITADEL_DATABASE_POSTGRES_ADMIN_PASSWORD         = random_password.database.result
    ZITADEL_DATABASE_POSTGRES_ADMIN_SSL_MODE         = "disable"
    ZITADEL_DATABASE_POSTGRES_ADMIN_EXISTINGDATABASE = var.database_name

    ZITADEL_FIRSTINSTANCE_ORG_NAME                         = var.default_org_name
    ZITADEL_FIRSTINSTANCE_ORG_HUMAN_USERNAME               = var.initial_admin_username
    ZITADEL_FIRSTINSTANCE_ORG_HUMAN_PASSWORD               = local.initial_admin_password
    ZITADEL_FIRSTINSTANCE_ORG_HUMAN_PASSWORDCHANGEREQUIRED = "false"

    ZITADEL_LOGSTORE_ACCESS_STDOUT_ENABLED = "true"
  }

  # Idempotent database and role setup. Pipes SQL to psql stdin so psql interpolates :"ident" and :'value' safely.
  # The command text must be constant: the provider fails on an unknown value in a command.
  create_database_script = <<-EOT
    set -eu
    until pg_isready -q; do sleep 2; done

    role_exists="$(printf '%s\n' "SELECT 1 FROM pg_roles WHERE rolname = :'role';" | psql -v ON_ERROR_STOP=1 -d postgres -v role="$ZITADEL_DB_USER" -tA)"
    if [ "$role_exists" = "1" ]; then
      printf '%s\n' "ALTER ROLE :\"role\" WITH LOGIN CREATEDB CREATEROLE PASSWORD :'password';" | psql -v ON_ERROR_STOP=1 -d postgres -v role="$ZITADEL_DB_USER" -v password="$ZITADEL_DB_PASSWORD"
    else
      printf '%s\n' "CREATE ROLE :\"role\" WITH LOGIN CREATEDB CREATEROLE PASSWORD :'password';" | psql -v ON_ERROR_STOP=1 -d postgres -v role="$ZITADEL_DB_USER" -v password="$ZITADEL_DB_PASSWORD"
    fi

    db_exists="$(printf '%s\n' "SELECT 1 FROM pg_database WHERE datname = :'db';" | psql -v ON_ERROR_STOP=1 -d postgres -v db="$ZITADEL_DB_NAME" -tA)"
    if [ "$db_exists" != "1" ]; then
      printf '%s\n' "CREATE DATABASE :\"db\" OWNER :\"role\";" | psql -v ON_ERROR_STOP=1 -d postgres -v db="$ZITADEL_DB_NAME" -v role="$ZITADEL_DB_USER"
    fi

    printf '%s\n' \
      "GRANT ALL PRIVILEGES ON DATABASE :\"db\" TO :\"role\";" \
      "ALTER SCHEMA public OWNER TO :\"role\";" \
      | psql -v ON_ERROR_STOP=1 -d "$ZITADEL_DB_NAME" -v db="$ZITADEL_DB_NAME" -v role="$ZITADEL_DB_USER"
  EOT
}

resource "random_password" "database" {
  length  = 32
  special = false
}

resource "random_password" "masterkey" {
  count   = var.masterkey == null ? 1 : 0
  length  = 32
  special = false
}

resource "random_password" "initial_admin" {
  count            = var.initial_admin_password == null ? 1 : 0
  length           = 24
  min_upper        = 2
  min_lower        = 2
  min_numeric      = 2
  min_special      = 2
  override_special = "!@#%^-_=+"
}

# An OCI container reads its network settings only when it starts, and Incus changes a device without a restart.
resource "terraform_data" "helper_network" {
  input = var.network
}

resource "terraform_data" "zitadel_network" {
  input = [var.network, var.ipv4_address]
}

# An idle helper with the PostgreSQL client. It creates the dedicated database and non-superuser owner role.
# Secrets stay in the exec environment only and never enter the container configuration.
resource "incus_instance" "database" {
  name  = "${var.name}-database"
  image = local.database_client_image

  config = {
    "boot.autostart" = "true"
    "oci.entrypoint" = "sleep infinity"
  }

  device {
    name = "eth0"
    type = "nic"
    properties = {
      name    = "eth0"
      network = var.network
    }
  }

  wait_for {
    type = "ipv4"
    nic  = "eth0"
  }

  exec = {
    "10-create-database" = {
      command = ["sh", "-c", local.create_database_script]
      environment = {
        PGHOST              = var.database_host
        PGPORT              = tostring(var.database_port)
        PGUSER              = var.database_admin_username
        PGPASSWORD          = var.database_admin_password
        ZITADEL_DB_NAME     = var.database_name
        ZITADEL_DB_USER     = var.database_username
        ZITADEL_DB_PASSWORD = random_password.database.result
      }
      timeout = "5m"
    }
  }

  lifecycle {
    replace_triggered_by = [terraform_data.helper_network]
  }
}

resource "incus_instance" "zitadel" {
  depends_on = [incus_instance.database]

  name  = var.name
  image = local.zitadel_image

  config = merge(
    {
      "boot.autostart"   = "true"
      "boot.autorestart" = "true"
      "oci.entrypoint"   = "/app/zitadel start-from-init --masterkeyFromEnv"
    },
    { for name, value in local.zitadel_environment : "environment.${name}" => value },
  )

  device {
    name = "eth0"
    type = "nic"
    properties = {
      name           = "eth0"
      network        = var.network
      "ipv4.address" = var.ipv4_address
    }
  }

  wait_for {
    type = "ipv4"
    nic  = "eth0"
  }

  lifecycle {
    replace_triggered_by = [incus_instance.database, terraform_data.zitadel_network]
  }
}
