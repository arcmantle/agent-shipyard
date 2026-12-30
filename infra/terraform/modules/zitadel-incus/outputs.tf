output "issuer_url" {
  description = "OIDC issuer URL for relying-party services, for example the oidc_issuer input of logbook-incus."
  value       = local.issuer_url
}

output "discovery_url" {
  description = "OpenID Connect discovery document URL."
  value       = "${local.issuer_url}/.well-known/openid-configuration"
}

output "console_url" {
  description = "Zitadel management console URL."
  value       = "${local.issuer_url}/ui/console"
}

output "upstream_url" {
  description = "Target of the reverse proxy on the Incus network. Forward traffic over HTTP/2 (h2c) with Host and X-Forwarded-Proto headers preserved."
  value       = "http://${var.ipv4_address}:${local.port}"
  depends_on  = [incus_instance.zitadel]
}

output "upstream_protocol" {
  description = "Protocol that the reverse proxy must use to reach upstream_url."
  value       = "h2c"
}

output "instance_name" {
  description = "Name of the Zitadel Incus instance."
  value       = incus_instance.zitadel.name
}

output "database" {
  description = "Name of the Zitadel PostgreSQL database and its non-superuser owner role."
  value       = local.database
}

output "initial_admin_username" {
  description = "Username of the initial Zitadel instance administrator created on first start."
  value       = var.initial_admin_username
}

output "initial_admin_password" {
  description = "Initial password of the Zitadel instance administrator created on first start."
  value       = local.initial_admin_password
  sensitive   = true
}

output "masterkey" {
  description = "Zitadel masterkey used to encrypt secrets at rest. Back this value up securely."
  value       = local.masterkey
  sensitive   = true
}
