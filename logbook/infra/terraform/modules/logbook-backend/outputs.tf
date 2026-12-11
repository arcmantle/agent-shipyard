output "service_url" {
  description = "URL for `agent-issues auth login --url` and the hosted site."
  value       = var.custom_domain == null ? "https://${azurerm_container_app.api.ingress[0].fqdn}" : "https://${var.custom_domain}"
}

output "container_app_fqdn" {
  description = "Target for the custom domain CNAME record."
  value       = azurerm_container_app.api.ingress[0].fqdn
}

output "custom_domain_verification_id" {
  description = "Value for the asuid.<custom domain> TXT record."
  value       = azurerm_container_app.api.custom_domain_verification_id
  sensitive   = true
}

output "entra_client_id" {
  value = local.client_id
}

output "entra_tenant_id" {
  value = local.tenant_id
}

output "postgresql_fqdn" {
  value = azurerm_postgresql_flexible_server.logbook.fqdn
}

output "agent_logbook_database" {
  description = "Names of the isolated agent_logbook database and its three PostgreSQL roles. Null when the database is not enabled."
  value = var.agent_logbook_database_enabled ? {
    database   = local.agent_logbook.database_name
    owner_role = local.agent_logbook.owner_role
    runtime    = local.agent_logbook.roles.runtime
    migration  = local.agent_logbook.roles.migration
  } : null
}

output "agent_logbook_setup_config" {
  description = "Database setup settings for the agent_logbook database, in the shape of DATABASE_SETUP_CONFIG. Null when the database is not enabled."
  sensitive   = true
  value = var.agent_logbook_database_enabled ? {
    database_url = "postgres://${local.database_host}/${local.agent_logbook.database_name}?sslmode=verify-full"
    tenant_id    = local.tenant_id
    owner_role   = local.agent_logbook.owner_role
    identities = {
      for kind, identity in local.agent_logbook_identities : kind => {
        client_id    = identity.client_id
        principal_id = identity.principal_id
        role         = identity.role
      }
    }
  } : null
}
