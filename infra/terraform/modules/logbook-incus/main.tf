# The Logbook API on an Incus server, with its own database on an existing PostgreSQL 16 server.
# Every step runs through the Incus API, so Terraform needs no route to the instance network.

locals {
  # Incus names an OCI image <remote>:<repository>, so the registry host moves into the provider remote.
  api_image             = "${var.registry_remote}:${replace(var.api_image, "/^[^/]+//", "")}"
  database_client_image = "${var.database_client_registry_remote}:${replace(var.database_client_image, "/^[^/]+//", "")}"

  api_port = 8080
  # The user "app" of the .NET base image.
  api_uid = 1654

  # The names are fixed, so one PostgreSQL server holds one installation.
  database = {
    database   = "agent_logbook"
    owner_role = "agent_logbook_owner"
    runtime    = "agent_logbook_runtime"
    migration  = "agent_logbook_migration"
  }
  # The bridge is private, and the PostgreSQL server of incus-postgres has no certificate.
  database_address = "${var.database_host}:${var.database_port}/${local.database.database}?sslmode=disable"

  api_environment = {
    DATABASE_URL      = "postgres://${local.database.runtime}@${local.database_address}"
    DATABASE_PASSWORD = random_password.database["runtime"].result
    ENTRA_TENANT_ID   = local.tenant_id
    ENTRA_CLIENT_ID   = local.client_id
    HOST              = "0.0.0.0"
    PORT              = tostring(local.api_port)
  }

  setup_environment = merge(local.api_environment, {
    DATABASE_SETUP_CONFIG = jsonencode({
      database_url = "postgres://${local.database_address}"
      owner_role   = local.database.owner_role
      identities = {
        setup     = { role = var.database_admin_username }
        runtime   = { role = local.database.runtime }
        migration = { role = local.database.migration }
      }
    })
    DATABASE_SETUP_PASSWORD     = var.database_admin_password
    DATABASE_MIGRATION_PASSWORD = random_password.database["migration"].result
  })

  # Does nothing when the database exists.
  create_database_script = <<-EOT
    set -eu
    until pg_isready -q; do sleep 2; done
    found="$(psql -v ON_ERROR_STOP=1 -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '${local.database.database}'")"
    [ "$found" = 1 ] || createdb ${local.database.database}
  EOT

  # The apply succeeds only when the API answers ready, which includes a database check. The probe uses the
  # static address, so it also fails when the instance did not get that address. The image has bash but no curl.
  # The command text must be constant: the provider fails on a value that is unknown in a command.
  ready_script = <<-EOT
    for attempt in $(seq 1 45); do
      if { printf 'GET /health/ready HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n' >&3 && IFS= read -r -t 5 status <&3; } 2>/dev/null 3<>"/dev/tcp/$API_ADDRESS/${local.api_port}"; then
        case "$status" in *" 200 "*) exit 0 ;; esac
      fi
      sleep 2
    done
    echo "The API is not ready on $API_ADDRESS:${local.api_port}. Read its log, and check that the address is free and outside the DHCP range." >&2
    exit 1
  EOT
}

resource "random_password" "database" {
  for_each = toset(["runtime", "migration"])
  length   = 32
  special  = false
}

# An OCI container reads its network settings only when it starts, and Incus changes a device without a restart.
resource "terraform_data" "helper_network" {
  input = var.network
}

resource "terraform_data" "api_network" {
  input = [var.network, var.ipv4_address]
}

# An idle helper with the PostgreSQL client. The setup of the API needs an existing empty database.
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
        PGHOST     = var.database_host
        PGPORT     = tostring(var.database_port)
        PGUSER     = var.database_admin_username
        PGPASSWORD = var.database_admin_password
      }
      timeout = "5m"
    }
  }

  lifecycle {
    replace_triggered_by = [terraform_data.helper_network]
  }
}

# An idle helper with the API image that runs the one-shot database setup. A failed setup fails the apply.
# It runs again when the image or a setting changes. The secrets are only in the environment of the command.
resource "incus_instance" "setup" {
  depends_on = [incus_instance.database]

  name  = "${var.name}-setup"
  image = local.api_image

  config = {
    "boot.autostart" = "true"
    "oci.entrypoint" = "sleep infinity"
    "oci.uid"        = tostring(local.api_uid)
    "oci.gid"        = tostring(local.api_uid)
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
    "10-setup" = {
      # The executable ignores an unknown argument and then starts the server, so keep this argument exact.
      command     = ["dotnet", "AgentLogbook.ProductionApi.dll", "--setup-only"]
      working_dir = "/app"
      uid         = local.api_uid
      gid         = local.api_uid
      environment = local.setup_environment
      timeout     = "10m"
    }
  }

  lifecycle {
    replace_triggered_by = [terraform_data.helper_network]
  }
}

resource "incus_instance" "api" {
  depends_on = [incus_instance.setup]

  name  = "${var.name}-api"
  image = local.api_image

  config = merge(
    {
      "boot.autostart"   = "true"
      "boot.autorestart" = "true"
      "oci.uid"          = tostring(local.api_uid)
      "oci.gid"          = tostring(local.api_uid)
    },
    { for name, value in local.api_environment : "environment.${name}" => value },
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

  exec = {
    "10-wait-ready" = {
      command     = ["bash", "-c", local.ready_script]
      environment = { API_ADDRESS = var.ipv4_address }
      uid         = local.api_uid
      gid         = local.api_uid
      timeout     = "6m"
    }
  }

  lifecycle {
    # Incus applies changed settings only at a start. The API also stays down while a new setup runs.
    replace_triggered_by = [incus_instance.setup, terraform_data.api_network]
  }
}
