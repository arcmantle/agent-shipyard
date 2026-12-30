output "oidc_issuer" {
  description = "Entra ID v2 OIDC issuer URL, compatible with logbook-incus oidc_issuer."
  value       = "https://login.microsoftonline.com/${local.tenant_id}/v2.0"
}

output "oidc_client_id" {
  description = "Application (client) ID for web sign-in, compatible with logbook-incus oidc_client_id."
  value       = local.client_id
}

output "oidc_cli_client_id" {
  description = "Application (client) ID for CLI sign-in, compatible with logbook-incus oidc_cli_client_id."
  value       = local.client_id
}

output "oidc_audience" {
  description = "Expected JWT audience (aud) for Entra ID v2 tokens, compatible with logbook-incus oidc_audience."
  value       = local.client_id
}

output "oidc_scopes" {
  description = "OIDC scopes for web and CLI sign-in, compatible with logbook-incus oidc_scopes."
  value       = tolist(["openid", "profile", "email", "offline_access", "api://${local.client_id}/access_as_user"])
}

output "oidc_subject_claim" {
  description = "Recommended JWT subject claim for Entra ID v2 (\"oid\"), compatible with logbook-incus oidc_subject_claim."
  value       = "oid"
}

output "entra_client_id" {
  description = "Entra ID application (client) ID."
  value       = local.client_id
}

output "entra_tenant_id" {
  description = "Entra ID tenant ID."
  value       = local.tenant_id
}

output "admin_consent_commands" {
  description = "Commands for an administrator when Terraform does not grant the consent: without consent, users who are not administrators cannot sign in. Empty when Terraform grants it."
  value = local.grant_admin_consent ? [] : [
    "az ad app permission grant --id ${local.client_id} --api ${local.client_id} --scope access_as_user",
    "az ad app permission grant --id ${local.client_id} --api ${local.microsoft_graph_client_id} --scope \"openid profile email offline_access\"",
  ]
}
