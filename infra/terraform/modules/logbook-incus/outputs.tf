output "service_url" {
  description = "URL for `alog auth login --url` and the hosted site."
  value       = "https://${var.public_domain}"
}

output "upstream_url" {
  description = "Target of the reverse proxy on the Incus network."
  value       = "http://${var.ipv4_address}:${local.api_port}"
  depends_on  = [incus_instance.api]
}

output "api_instance_name" {
  value = incus_instance.api.name
}

output "database" {
  description = "Names of the control and data databases and of their PostgreSQL roles."
  value       = local.database
}

output "setup_environment" {
  description = "Environment variables required to run `dotnet AgentLogbook.ProductionApi.dll --setup-only` in the setup container."
  value       = local.setup_environment
  sensitive   = true
}
