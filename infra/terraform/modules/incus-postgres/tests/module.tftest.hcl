mock_provider "incus" {}

mock_provider "random" {}

# The runs only plan: the data volume has prevent_destroy, so a test must not create it.
override_resource {
  target          = random_password.admin
  override_during = plan
  values = {
    result = "test-admin-password"
  }
}

variables {
  ipv4_address = "192.0.2.10"
}

run "shared_server" {
  command = plan

  assert {
    condition = (
      incus_storage_volume.data.name == "postgres-data" &&
      incus_storage_volume.data.pool == "default" &&
      length(keys(incus_storage_volume.data.config)) == 0
    )
    error_message = "The data must be on its own volume in the default pool, without a snapshot schedule."
  }

  assert {
    condition = (
      incus_instance.postgres.image == "docker:library/postgres:16-alpine" &&
      one([for device in incus_instance.postgres.device : device.properties if device.name == "eth0"]) == tomap({ name = "eth0", network = "incusbr0", "ipv4.address" = "192.0.2.10" }) &&
      one([for device in incus_instance.postgres.device : device.properties if device.name == "data"]) == tomap({ path = "/var/lib/postgresql/data", pool = "default", source = "postgres-data" })
    )
    error_message = "The server must run PostgreSQL 16 from the OCI remote with a static IPv4 address and the data volume."
  }

  assert {
    condition = (
      nonsensitive(incus_instance.postgres.config["environment.POSTGRES_PASSWORD"]) == "test-admin-password" &&
      incus_instance.postgres.config["environment.PGDATA"] == "/var/lib/postgresql/data/pgdata" &&
      incus_instance.postgres.config["boot.autostart"] == "true" &&
      incus_instance.postgres.config["boot.autorestart"] == "true"
    )
    error_message = "The server must use the generated password, keep its data on the volume, and restart."
  }

  assert {
    condition = (
      strcontains(incus_instance.postgres.exec["10-wait-ready"].command[2], "pg_isready -q -h \"$SERVER_ADDRESS\"") &&
      incus_instance.postgres.exec["10-wait-ready"].environment["SERVER_ADDRESS"] == "192.0.2.10" &&
      strcontains(join(" ", incus_instance.postgres.exec["20-restrict-public-connect"].command), "REVOKE CONNECT ON DATABASE postgres, template1 FROM PUBLIC")
    )
    error_message = "The module must wait for the server and close the shared databases to PUBLIC."
  }

  assert {
    condition = (
      output.host == "192.0.2.10" &&
      output.port == 5432 &&
      output.admin_username == "postgres" &&
      nonsensitive(output.admin_password) == "test-admin-password" &&
      issensitive(output.admin_password) &&
      output.data_volume == { pool = "default", name = "postgres-data" } &&
      !strcontains(jsonencode([output.host, output.port, output.admin_username, output.instance_name, output.data_volume]), "test-admin-password")
    )
    error_message = "Other applications must get the connection, and only the password output may hold the secret."
  }
}

run "custom_network_pool_and_snapshots" {
  command = plan

  variables {
    name              = "shared-db"
    network           = "appbr0"
    storage_pool      = "tank"
    volume_size       = "20GiB"
    snapshot_schedule = "@daily"
    snapshot_expiry   = "2w"
  }

  assert {
    condition = (
      incus_storage_volume.data.name == "shared-db-data" &&
      incus_storage_volume.data.pool == "tank" &&
      incus_storage_volume.data.config == tomap({ size = "20GiB", "snapshots.schedule" = "@daily", "snapshots.expiry" = "2w" }) &&
      one([for device in incus_instance.postgres.device : device.properties.network if device.name == "eth0"]) == "appbr0"
    )
    error_message = "The pool, network, quota, and snapshot schedule must be configurable."
  }
}

run "address_with_prefix_is_refused" {
  command = plan

  variables {
    ipv4_address = "192.0.2.10/24"
  }

  expect_failures = [var.ipv4_address]
}
