terraform {
  required_version = ">= 1.11, < 2.0"

  # The state holds the generated database passwords. Keep it private, for example in an encrypted backend.

  required_providers {
    incus = {
      source  = "lxc/incus"
      version = "~> 1.2"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.0"
    }
  }
}

provider "incus" {
  default_remote               = var.incus_remote_name
  generate_client_certificates = true
  accept_remote_certificate    = var.accept_remote_certificate

  remote {
    name    = var.incus_remote_name
    address = var.incus_address
    token   = var.incus_token
  }

  # OCI registries. The Incus server downloads the images itself and needs skopeo for this.
  remote {
    name     = "docker"
    address  = "https://docker.io"
    protocol = "oci"
    public   = true
  }

  remote {
    name     = "ghcr"
    address  = "https://ghcr.io"
    protocol = "oci"
    public   = true
  }
}

variable "incus_address" {
  description = "HTTPS address of the Incus API, for example https://incus.example.ts.net:8443."
  type        = string
}

variable "incus_remote_name" {
  description = "Local name of the Incus server in the Incus client configuration."
  type        = string
  default     = "homelab"
}

variable "incus_token" {
  description = "One-time trust token of `incus config trust add`. Only the first run needs it."
  type        = string
  default     = null
  sensitive   = true
}

variable "accept_remote_certificate" {
  description = "Trust the server certificate on first use. Leave false when the certificate is already in the client configuration."
  type        = bool
  default     = false
}

variable "public_domain" {
  type = string
}

variable "api_image" {
  type = string
}

variable "postgres_ipv4_address" {
  description = "Static IPv4 address of the shared PostgreSQL server in the subnet of the network."
  type        = string
}

variable "api_ipv4_address" {
  description = "Static IPv4 address of the API in the subnet of the network."
  type        = string
}

variable "control_database_name" {
  description = "Control database of Logbook. Null takes the default of the module, agent_logbook_control."
  type        = string
  default     = null
}

variable "data_database_name" {
  description = "Shared data database of Logbook. Null takes the default of the module, agent_logbook_data."
  type        = string
  default     = null
}

variable "network" {
  type    = string
  default = "incusbr0"
}

variable "storage_pool" {
  type    = string
  default = "default"
}

variable "snapshot_schedule" {
  type    = string
  default = "@daily"
}

variable "snapshot_expiry" {
  type    = string
  default = "2w"
}

variable "oidc_issuer" {
  description = "HTTPS OIDC issuer URL (for example module.zitadel.issuer_url or module.entra_oidc.oidc_issuer)."
  type        = string
}

variable "oidc_client_id" {
  description = "OIDC client ID for hosted web sign-in (and CLI sign-in when oidc_cli_client_id is null)."
  type        = string
}

variable "oidc_cli_client_id" {
  description = "Optional separate OIDC client ID for CLI sign-in (for example a Zitadel Native app)."
  type        = string
  default     = null
}

variable "oidc_audience" {
  description = "Expected JWT audience (aud) validated by the production API."
  type        = string
}

variable "oidc_scopes" {
  description = "OIDC scopes advertised in /.well-known/agent-logbook."
  type        = list(string)
  default     = ["openid", "profile", "email", "offline_access"]
}

variable "oidc_subject_claim" {
  description = "Optional JWT claim name used as the external subject identity (defaults to sub; use \"oid\" for Entra ID v2)."
  type        = string
  default     = null
}

variable "access_approval_mode" {
  description = "Whether first-time authenticated users require Instance admin approval (\"required\") or auto-approve (\"auto\")."
  type        = string
  default     = "required"
}

variable "bootstrap_admin_email" {
  description = "Optional verified email address seeded as an Instance admin on sign-in."
  type        = string
  default     = null
}

variable "bootstrap_admin_subject" {
  description = "Optional external subject identity seeded as an Instance admin on sign-in."
  type        = string
  default     = null
}

# Shared by all your applications. Give other applications its outputs.
module "postgres" {
  source = "../../modules/incus-postgres"

  ipv4_address      = var.postgres_ipv4_address
  network           = var.network
  storage_pool      = var.storage_pool
  snapshot_schedule = var.snapshot_schedule
  snapshot_expiry   = var.snapshot_expiry
}

module "logbook" {
  source = "../../modules/logbook-incus"

  public_domain           = var.public_domain
  api_image               = var.api_image
  ipv4_address            = var.api_ipv4_address
  network                 = var.network
  database_host           = module.postgres.host
  database_port           = module.postgres.port
  database_admin_username = module.postgres.admin_username
  database_admin_password = module.postgres.admin_password
  control_database_name   = var.control_database_name
  data_database_name      = var.data_database_name

  oidc_issuer             = var.oidc_issuer
  oidc_client_id          = var.oidc_client_id
  oidc_cli_client_id      = var.oidc_cli_client_id
  oidc_audience           = var.oidc_audience
  oidc_scopes             = var.oidc_scopes
  oidc_subject_claim      = var.oidc_subject_claim
  access_approval_mode    = var.access_approval_mode
  bootstrap_admin_email   = var.bootstrap_admin_email
  bootstrap_admin_subject = var.bootstrap_admin_subject
}

output "service_url" {
  value = module.logbook.service_url
}

output "upstream_url" {
  value = module.logbook.upstream_url
}

output "database" {
  value = module.logbook.database
}

output "postgres_host" {
  value = module.postgres.host
}

output "postgres_admin_password" {
  value     = module.postgres.admin_password
  sensitive = true
}

output "setup_environment" {
  value     = module.logbook.setup_environment
  sensitive = true
}
