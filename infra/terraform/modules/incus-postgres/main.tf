# One PostgreSQL 16 server for several applications, as an Incus OCI container with its data on a separate volume.

locals {
  # Incus names an OCI image <remote>:<repository>, so the registry host moves into the provider remote.
  image          = "${var.registry_remote}:${replace(var.image, "/^[^/]+//", "")}"
  port           = 5432
  admin_username = "postgres"
  data_path      = "/var/lib/postgresql/data"
}

# Superuser password. PostgreSQL reads it only when it initializes an empty data volume.
resource "random_password" "admin" {
  length  = 32
  special = false
}

resource "incus_storage_volume" "data" {
  name = "${var.name}-data"
  pool = var.storage_pool
  config = merge(
    var.volume_size == null ? {} : { size = var.volume_size },
    var.snapshot_schedule == null ? {} : { "snapshots.schedule" = var.snapshot_schedule },
    var.snapshot_expiry == null ? {} : { "snapshots.expiry" = var.snapshot_expiry },
  )

  # The volume holds the data of every application on this server. Remove this guard only to destroy that data.
  lifecycle {
    prevent_destroy = true
  }
}

# An OCI container reads its network settings only when it starts, and Incus changes a device without a restart.
resource "terraform_data" "network" {
  input = [var.network, var.ipv4_address]
}

resource "incus_instance" "postgres" {
  name  = var.name
  image = local.image

  config = {
    "boot.autostart"   = "true"
    "boot.autorestart" = "true"
    # A subdirectory of the volume, so PostgreSQL owns an empty data directory.
    "environment.PGDATA"            = "${local.data_path}/pgdata"
    "environment.POSTGRES_PASSWORD" = random_password.admin.result
  }

  device {
    name = "eth0"
    type = "nic"
    properties = {
      name           = "eth0"
      network        = var.network
      "ipv4.address" = var.ipv4_address
    }
  }

  device {
    name = "data"
    type = "disk"
    properties = {
      path   = local.data_path
      pool   = incus_storage_volume.data.pool
      source = incus_storage_volume.data.name
    }
  }

  wait_for {
    type = "ipv4"
    nic  = "eth0"
  }

  # The commands run through the Incus API, so Terraform needs no route to the server.
  # The command text must be constant: the provider fails on a value that is unknown in a command.
  exec = {
    # The first start listens on TCP only after the initialization is complete. The static address
    # also shows that the instance got that address.
    "10-wait-ready" = {
      command     = ["sh", "-c", "until pg_isready -q -h \"$SERVER_ADDRESS\" -U ${local.admin_username}; do sleep 2; done"]
      environment = { SERVER_ADDRESS = var.ipv4_address }
      timeout     = "5m"
    }
    # PostgreSQL lets every role connect to every database by default. Keep application roles out of the shared ones.
    "20-restrict-public-connect" = {
      command = ["psql", "-U", local.admin_username, "-v", "ON_ERROR_STOP=1", "-c", "REVOKE CONNECT ON DATABASE postgres, template1 FROM PUBLIC"]
      timeout = "1m"
    }
  }

  lifecycle {
    replace_triggered_by = [terraform_data.network]
  }
}
