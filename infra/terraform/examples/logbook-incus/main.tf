terraform {
  required_version = ">= 1.11, < 2.0"

  # The state holds the generated database passwords. Keep it private, for example in an encrypted backend.

  required_providers {
    azuread = {
      source  = "hashicorp/azuread"
      version = "~> 3.0"
    }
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

# The explicit tenant stops an apply from creating the app registration in another tenant of your az login.
provider "azuread" {
  tenant_id = var.entra_tenant_id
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

variable "entra_tenant_id" {
  description = "Your Entra ID tenant. A free tenant is enough."
  type        = string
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

variable "existing_entra_client_id" {
  description = "Use an existing app registration, for example the one of an earlier deployment. Import its app roles first."
  type        = string
  default     = null
}

variable "manage_existing_redirect_uris" {
  description = "Add the SPA redirect URI to the existing app registration."
  type        = bool
  default     = true
}

variable "grant_admin_consent" {
  description = "Grant admin consent for sign-in. Null grants it for a new app registration only."
  type        = bool
  default     = null
}

variable "user_roles" {
  description = "Entra user or group object IDs mapped to reader, writer, or admin."
  type        = map(string)
  default     = {}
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

  existing_entra_client_id      = var.existing_entra_client_id
  manage_existing_redirect_uris = var.manage_existing_redirect_uris
  grant_admin_consent           = var.grant_admin_consent
  user_roles                    = var.user_roles
}

output "admin_consent_commands" {
  value = module.logbook.admin_consent_commands
}

output "service_url" {
  value = module.logbook.service_url
}

output "upstream_url" {
  value = module.logbook.upstream_url
}

output "entra_client_id" {
  value = module.logbook.entra_client_id
}

output "entra_tenant_id" {
  value = module.logbook.entra_tenant_id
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
