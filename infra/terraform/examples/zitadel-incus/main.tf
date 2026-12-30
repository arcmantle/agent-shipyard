terraform {
  required_version = ">= 1.11, < 2.0"

  # The state holds the generated database password, masterkey, and initial admin password.
  # Keep it private, for example in an encrypted backend.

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

variable "name" {
  description = "Name of the Zitadel instance and prefix of the database helper instance."
  type        = string
  default     = "zitadel"
}

variable "public_domain" {
  description = "Public HTTPS host name of the OIDC broker, for example auth.example.com."
  type        = string
}

variable "ipv4_address" {
  description = "Static IPv4 address of Zitadel in the subnet of the network, outside its DHCP range."
  type        = string
}

variable "network" {
  description = "Managed Incus bridge network of the instances."
  type        = string
  default     = "incusbr0"
}

variable "zitadel_image" {
  description = "Zitadel OCI image with its registry host. Null uses the module default."
  type        = string
  default     = null
}

variable "database_host" {
  description = "IPv4 address of the existing PostgreSQL 16 server on the Incus network."
  type        = string
}

variable "database_port" {
  description = "TCP port of the existing PostgreSQL 16 server."
  type        = number
  default     = 5432
}

variable "database_name" {
  description = "PostgreSQL database name for Zitadel. Null uses the module default (zitadel)."
  type        = string
  default     = null
}

variable "database_username" {
  description = "Non-superuser PostgreSQL role for Zitadel. Null uses the module default (zitadel)."
  type        = string
  default     = null
}

variable "database_admin_username" {
  description = "PostgreSQL superuser that creates the Zitadel database and role."
  type        = string
  default     = "postgres"
}

variable "database_admin_password" {
  description = "Password of database_admin_username."
  type        = string
  sensitive   = true
}

variable "default_org_name" {
  description = "Initial Zitadel organization name. Null uses the module default."
  type        = string
  default     = null
}

variable "initial_admin_username" {
  description = "Initial Zitadel administrator username. Null uses the module default."
  type        = string
  default     = null
}

module "zitadel" {
  source = "../../modules/zitadel-incus"

  name                    = var.name
  public_domain           = var.public_domain
  ipv4_address            = var.ipv4_address
  network                 = var.network
  zitadel_image           = var.zitadel_image
  database_host           = var.database_host
  database_port           = var.database_port
  database_name           = var.database_name
  database_username       = var.database_username
  database_admin_username = var.database_admin_username
  database_admin_password = var.database_admin_password
  default_org_name        = var.default_org_name
  initial_admin_username  = var.initial_admin_username
}

output "issuer_url" {
  value = module.zitadel.issuer_url
}

output "discovery_url" {
  value = module.zitadel.discovery_url
}

output "console_url" {
  value = module.zitadel.console_url
}

output "upstream_url" {
  value = module.zitadel.upstream_url
}

output "upstream_protocol" {
  value = module.zitadel.upstream_protocol
}

output "instance_name" {
  value = module.zitadel.instance_name
}

output "database" {
  value = module.zitadel.database
}

output "initial_admin_username" {
  value = module.zitadel.initial_admin_username
}

output "initial_admin_password" {
  value     = module.zitadel.initial_admin_password
  sensitive = true
}

output "masterkey" {
  value     = module.zitadel.masterkey
  sensitive = true
}
