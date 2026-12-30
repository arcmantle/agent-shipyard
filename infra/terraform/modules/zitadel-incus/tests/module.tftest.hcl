mock_provider "incus" {}

mock_provider "random" {}

override_resource {
  target          = random_password.database
  override_during = plan
  values = {
    result = "test-zitadel-db-password"
  }
}

override_resource {
  target          = random_password.masterkey[0]
  override_during = plan
  values = {
    result = "12345678901234567890123456789012"
  }
}

override_resource {
  target          = random_password.initial_admin[0]
  override_during = plan
  values = {
    result = "TestAdminPassw0rd!234567"
  }
}

variables {
  public_domain           = "auth.example.com"
  ipv4_address            = "192.0.2.30"
  database_host           = "192.0.2.10"
  database_admin_password = "test-admin-password"
}

run "shared_oidc_broker" {
  command = plan

  assert {
    condition = (
      incus_instance.zitadel.name == "zitadel" &&
      incus_instance.zitadel.image == "ghcr:zitadel/zitadel:v2.71.15" &&
      one(incus_instance.zitadel.device).properties == tomap({ name = "eth0", network = "incusbr0", "ipv4.address" = "192.0.2.30" }) &&
      incus_instance.zitadel.config["boot.autostart"] == "true" &&
      incus_instance.zitadel.config["boot.autorestart"] == "true" &&
      incus_instance.zitadel.config["oci.entrypoint"] == "/app/zitadel start-from-init --masterkeyFromEnv"
    )
    error_message = "Zitadel must run from the configured OCI remote on a static IPv4 address with autostart, autorestart, and start-from-init --masterkeyFromEnv."
  }

  assert {
    condition = (
      incus_instance.zitadel.config["environment.ZITADEL_PORT"] == "8080" &&
      incus_instance.zitadel.config["environment.ZITADEL_EXTERNALDOMAIN"] == "auth.example.com" &&
      incus_instance.zitadel.config["environment.ZITADEL_EXTERNALPORT"] == "443" &&
      incus_instance.zitadel.config["environment.ZITADEL_EXTERNALSECURE"] == "true" &&
      incus_instance.zitadel.config["environment.ZITADEL_TLS_ENABLED"] == "false" &&
      nonsensitive(incus_instance.zitadel.config["environment.ZITADEL_MASTERKEY"]) == "12345678901234567890123456789012"
    )
    error_message = "Zitadel must configure external HTTPS termination for public_domain and listen on plain HTTP/2 port 8080."
  }

  assert {
    condition = (
      incus_instance.zitadel.config["environment.ZITADEL_DATABASE_POSTGRES_HOST"] == "192.0.2.10" &&
      incus_instance.zitadel.config["environment.ZITADEL_DATABASE_POSTGRES_PORT"] == "5432" &&
      incus_instance.zitadel.config["environment.ZITADEL_DATABASE_POSTGRES_DATABASE"] == "zitadel" &&
      incus_instance.zitadel.config["environment.ZITADEL_DATABASE_POSTGRES_USER_USERNAME"] == "zitadel" &&
      nonsensitive(incus_instance.zitadel.config["environment.ZITADEL_DATABASE_POSTGRES_USER_PASSWORD"]) == "test-zitadel-db-password" &&
      incus_instance.zitadel.config["environment.ZITADEL_DATABASE_POSTGRES_ADMIN_USERNAME"] == "zitadel" &&
      nonsensitive(incus_instance.zitadel.config["environment.ZITADEL_DATABASE_POSTGRES_ADMIN_PASSWORD"]) == "test-zitadel-db-password" &&
      incus_instance.zitadel.config["environment.ZITADEL_DATABASE_POSTGRES_ADMIN_EXISTINGDATABASE"] == "zitadel" &&
      !strcontains(jsonencode(nonsensitive(incus_instance.zitadel.config)), "test-admin-password")
    )
    error_message = "Zitadel must connect with its scoped PostgreSQL role and must never receive the PostgreSQL superuser password."
  }

  assert {
    condition = (
      output.issuer_url == "https://auth.example.com" &&
      output.discovery_url == "https://auth.example.com/.well-known/openid-configuration" &&
      output.console_url == "https://auth.example.com/ui/console" &&
      output.upstream_url == "http://192.0.2.30:8080" &&
      output.upstream_protocol == "h2c" &&
      output.instance_name == "zitadel" &&
      output.database == { name = "zitadel", username = "zitadel" } &&
      output.initial_admin_username == "zitadel-admin" &&
      issensitive(output.initial_admin_password) &&
      issensitive(output.masterkey) &&
      alltrue([
        for secret in ["test-admin-password", "test-zitadel-db-password", "12345678901234567890123456789012", "TestAdminPassw0rd!234567"] :
        !strcontains(jsonencode([
          output.issuer_url,
          output.discovery_url,
          output.console_url,
          output.upstream_url,
          output.upstream_protocol,
          output.instance_name,
          output.database,
          output.initial_admin_username,
        ]), secret)
      ])
    )
    error_message = "Outputs must expose OIDC broker URLs and upstream target without leaking secrets into non-sensitive outputs."
  }
}

run "database_provisioning_helper" {
  command = plan

  assert {
    condition = (
      incus_instance.database.name == "zitadel-database" &&
      incus_instance.database.image == "docker:library/postgres:16-alpine" &&
      incus_instance.database.config["oci.entrypoint"] == "sleep infinity" &&
      !strcontains(jsonencode(nonsensitive(incus_instance.database.config)), "password") &&
      strcontains(incus_instance.database.exec["10-create-database"].command[2], "CREATE ROLE") &&
      strcontains(incus_instance.database.exec["10-create-database"].command[2], "CREATEDB CREATEROLE") &&
      strcontains(incus_instance.database.exec["10-create-database"].command[2], "CREATE DATABASE") &&
      incus_instance.database.exec["10-create-database"].environment["PGHOST"] == "192.0.2.10" &&
      incus_instance.database.exec["10-create-database"].environment["PGUSER"] == "postgres" &&
      nonsensitive(incus_instance.database.exec["10-create-database"].environment["PGPASSWORD"]) == "test-admin-password" &&
      incus_instance.database.exec["10-create-database"].environment["ZITADEL_DB_NAME"] == "zitadel" &&
      incus_instance.database.exec["10-create-database"].environment["ZITADEL_DB_USER"] == "zitadel" &&
      nonsensitive(incus_instance.database.exec["10-create-database"].environment["ZITADEL_DB_PASSWORD"]) == "test-zitadel-db-password"
    )
    error_message = "The database helper must provision the Zitadel role and database with secrets kept in the exec environment only."
  }
}

run "custom_configuration_and_explicit_secrets" {
  command = plan

  variables {
    name                   = "sso"
    network                = "appbr0"
    external_port          = 8443
    database_name          = "sso_broker"
    database_username      = "sso_runtime"
    default_org_name       = "Homelab"
    initial_admin_username = "broker-admin"
    masterkey              = "abcdefghijklmnopqrstuvwxyz123456"
    initial_admin_password = "CustomAdminPassw0rd!"
  }

  assert {
    condition = (
      length(random_password.masterkey) == 0 &&
      length(random_password.initial_admin) == 0 &&
      incus_instance.zitadel.name == "sso" &&
      incus_instance.database.name == "sso-database" &&
      one(incus_instance.zitadel.device).properties.network == "appbr0" &&
      nonsensitive(incus_instance.zitadel.config["environment.ZITADEL_MASTERKEY"]) == "abcdefghijklmnopqrstuvwxyz123456" &&
      nonsensitive(incus_instance.zitadel.config["environment.ZITADEL_FIRSTINSTANCE_ORG_HUMAN_PASSWORD"]) == "CustomAdminPassw0rd!" &&
      incus_instance.zitadel.config["environment.ZITADEL_FIRSTINSTANCE_ORG_NAME"] == "Homelab" &&
      incus_instance.zitadel.config["environment.ZITADEL_FIRSTINSTANCE_ORG_HUMAN_USERNAME"] == "broker-admin" &&
      output.issuer_url == "https://auth.example.com:8443" &&
      output.database == { name = "sso_broker", username = "sso_runtime" }
    )
    error_message = "Custom instance, network, database, port, and secret inputs must override defaults and skip random secret generation."
  }
}

run "public_domain_with_scheme_is_refused" {
  command = plan

  variables {
    public_domain = "https://auth.example.com"
  }

  expect_failures = [var.public_domain]
}

run "ipv4_address_with_prefix_is_refused" {
  command = plan

  variables {
    ipv4_address = "192.0.2.30/24"
  }

  expect_failures = [var.ipv4_address]
}

run "system_database_name_is_refused" {
  command = plan

  variables {
    database_name = "postgres"
  }

  expect_failures = [var.database_name]
}

run "masterkey_wrong_length_is_refused" {
  command = plan

  variables {
    masterkey = "too-short"
  }

  expect_failures = [var.masterkey]
}

run "image_without_registry_host_is_refused" {
  command = plan

  variables {
    zitadel_image = "zitadel/zitadel:v2.71.15"
  }

  expect_failures = [var.zitadel_image]
}
