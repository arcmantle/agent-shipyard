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

output "entra_client_id" {
  value = local.client_id
}

output "entra_tenant_id" {
  value = local.tenant_id
}

output "admin_consent_commands" {
  description = "Commands for an administrator when Terraform does not grant the consent: without consent, users who are not administrators cannot sign in. Empty when Terraform grants it."
  value = local.grant_admin_consent ? [] : [
    "az ad app permission grant --id ${local.client_id} --api ${local.client_id} --scope access_as_user",
    "az ad app permission grant --id ${local.client_id} --api ${local.microsoft_graph_client_id} --scope \"openid profile offline_access\"",
  ]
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
