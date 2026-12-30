mock_provider "incus" {}

mock_provider "random" {}

variables {
  incus_address           = "https://incus.example.com:8443"
  public_domain           = "auth.example.com"
  ipv4_address            = "192.0.2.30"
  database_host           = "192.0.2.10"
  database_admin_password = "test-admin-password"
}

run "shared_zitadel_broker" {
  command = plan

  assert {
    condition = (
      output.issuer_url == "https://auth.example.com" &&
      output.discovery_url == "https://auth.example.com/.well-known/openid-configuration" &&
      output.console_url == "https://auth.example.com/ui/console" &&
      output.upstream_url == "http://192.0.2.30:8080" &&
      output.upstream_protocol == "h2c" &&
      output.instance_name == "zitadel" &&
      output.database == { name = "zitadel", username = "zitadel" } &&
      output.initial_admin_username == "zitadel-admin"
    )
    error_message = "The example must wire the shared Zitadel broker to the existing PostgreSQL server and expose its OIDC outputs."
  }
}

run "custom_database_settings" {
  command = plan

  variables {
    name              = "sso"
    database_name     = "sso_db"
    database_username = "sso_user"
  }

  assert {
    condition = (
      output.instance_name == "sso" &&
      output.database == { name = "sso_db", username = "sso_user" }
    )
    error_message = "The example must pass custom instance and database settings to the module."
  }
}
