# The connection outputs depend on the instance, so a caller creates its databases only after the server is ready.

output "host" {
  description = "IPv4 address of the PostgreSQL server on the Incus network."
  value       = var.ipv4_address
  depends_on  = [incus_instance.postgres]
}

output "port" {
  value      = local.port
  depends_on = [incus_instance.postgres]
}

output "admin_username" {
  description = "PostgreSQL superuser. Applications use it only to create their own database and roles."
  value       = local.admin_username
  depends_on  = [incus_instance.postgres]
}

output "admin_password" {
  value      = random_password.admin.result
  sensitive  = true
  depends_on = [incus_instance.postgres]
}

output "instance_name" {
  value = incus_instance.postgres.name
}

output "data_volume" {
  description = "Storage pool and name of the data volume, for backups and snapshots."
  value = {
    pool = incus_storage_volume.data.pool
    name = incus_storage_volume.data.name
  }
}
