mock_provider "incus" {}

mock_provider "random" {}

variables {
  incus_address         = "https://incus.example.com:8443"
  public_domain         = "logbook.example.com"
  api_image             = "ghcr.io/arcmantle/logbook-api@sha256:1111111111111111111111111111111111111111111111111111111111111111"
  postgres_ipv4_address = "192.0.2.10"
  api_ipv4_address      = "192.0.2.20"
  oidc_issuer           = "https://auth.example.com"
  oidc_client_id        = "logbook-web-client"
  oidc_cli_client_id    = "logbook-cli-client"
  oidc_audience         = "logbook-project-id"
  bootstrap_admin_email = "admin@example.com"
}

# Plan only: the shared data volume has prevent_destroy.
run "shared_server_and_logbook" {
  command = plan

  assert {
    condition = (
      output.service_url == "https://logbook.example.com" &&
      output.upstream_url == "http://192.0.2.20:8080" &&
      output.postgres_host == "192.0.2.10" &&
      output.database.control_database == "agent_logbook_control" &&
      output.database.data_database == "agent_logbook_data"
    )
    error_message = "The example must connect the Logbook API to the control and data databases of the shared PostgreSQL server."
  }
}

run "configured_database_names" {
  command = plan

  variables {
    control_database_name = "logbook_control"
    data_database_name    = "logbook_data"
  }

  assert {
    condition = (
      output.database.control_database == "logbook_control" &&
      output.database.data_database == "logbook_data"
    )
    error_message = "The example must pass the database names to the module."
  }
}
