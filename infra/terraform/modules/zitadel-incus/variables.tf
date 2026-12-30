variable "name" {
  description = "Name of the Zitadel instance and prefix of the database helper instance."
  type        = string
  default     = "zitadel"

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{1,20}$", var.name))
    error_message = "The name must be 2-21 lowercase letters, digits, or hyphens, and start with a letter."
  }
}

variable "public_domain" {
  description = "Public HTTPS host name of the OIDC broker, for example auth.example.com. A reverse proxy must serve it."
  type        = string

  validation {
    condition     = can(regex("^[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)+$", var.public_domain))
    error_message = "Give the host name only, without a scheme, port, or path."
  }
}

variable "external_port" {
  description = "Public port visible to clients on public_domain."
  type        = number
  default     = 443

  validation {
    condition     = var.external_port >= 1 && var.external_port <= 65535 && floor(var.external_port) == var.external_port
    error_message = "The external port must be a whole number from 1 to 65535."
  }
}

variable "external_secure" {
  description = "True when clients reach public_domain over HTTPS through a reverse proxy."
  type        = bool
  default     = true
}

variable "zitadel_image" {
  description = "Zitadel OCI image with its registry host, for example ghcr.io/zitadel/zitadel:v2.71.15 or a digest reference."
  type        = string
  default     = "ghcr.io/zitadel/zitadel:v2.71.15"
  nullable    = false

  validation {
    condition     = can(regex("^([^/]*[.:][^/]*|localhost)/.+$", var.zitadel_image))
    error_message = "Give the image with its registry host, for example ghcr.io/zitadel/zitadel:v2.71.15."
  }
}

variable "registry_remote" {
  description = "Name of the Incus OCI provider remote for the registry host of zitadel_image."
  type        = string
  default     = "ghcr"
}

variable "database_client_image" {
  description = "PostgreSQL 16 OCI image that creates the database and runtime role. It needs psql and pg_isready."
  type        = string
  default     = "docker.io/library/postgres:16-alpine"

  validation {
    condition     = can(regex("^([^/]*[.:][^/]*|localhost)/.+$", var.database_client_image))
    error_message = "Give the image with its registry host, for example docker.io/library/postgres:16-alpine."
  }
}

variable "database_client_registry_remote" {
  description = "Name of the Incus OCI provider remote for the registry host of database_client_image."
  type        = string
  default     = "docker"
}

variable "ipv4_address" {
  description = "Static IPv4 address of Zitadel on the Incus bridge. It must be in the network subnet and outside its DHCP range."
  type        = string

  validation {
    condition     = can(cidrnetmask("${var.ipv4_address}/32"))
    error_message = "Give one IPv4 address without a prefix length."
  }
}

variable "network" {
  description = "Managed Incus bridge network of the instances. Zitadel reaches PostgreSQL over it without TLS, so it must be private."
  type        = string
  default     = "incusbr0"
}

variable "database_host" {
  description = "Address of the PostgreSQL 16 server on the network, for example the host output of the incus-postgres module."
  type        = string
}

variable "database_port" {
  description = "TCP port of the PostgreSQL server."
  type        = number
  default     = 5432
}

variable "database_name" {
  description = "PostgreSQL database for Zitadel. Give a name that no other application uses."
  type        = string
  default     = "zitadel"
  nullable    = false

  validation {
    condition     = can(regex("^[a-z_][a-z0-9_-]{0,62}$", var.database_name)) && !contains(["postgres", "template0", "template1"], var.database_name)
    error_message = "Give 1-63 lowercase letters, digits, underscores, or hyphens, starting with a letter or underscore, and no system database."
  }
}

variable "database_username" {
  description = "Non-superuser PostgreSQL role that owns the Zitadel database and runs Zitadel."
  type        = string
  default     = "zitadel"
  nullable    = false

  validation {
    condition     = can(regex("^[a-z][a-z0-9_-]{0,62}$", var.database_username)) && !startswith(var.database_username, "pg_")
    error_message = "Give 1-63 lowercase letters, digits, underscores, or hyphens, starting with a letter and not pg_."
  }
}

variable "database_admin_username" {
  description = "PostgreSQL superuser that creates the Zitadel database and role. Zitadel never receives it."
  type        = string
  default     = "postgres"

  validation {
    condition     = can(regex("^[a-z][a-z0-9_-]{0,62}$", var.database_admin_username)) && !startswith(var.database_admin_username, "pg_")
    error_message = "Give a lowercase PostgreSQL role name that does not start with pg_."
  }
}

variable "database_admin_password" {
  description = "Password of database_admin_username. Used only during database provisioning."
  type        = string
  sensitive   = true
}

variable "masterkey" {
  description = "Optional 32-character Zitadel masterkey for encrypting secrets at rest. When null, Terraform generates one. Do not change it after first start."
  type        = string
  default     = null
  sensitive   = true

  validation {
    condition     = var.masterkey == null ? true : length(var.masterkey) == 32
    error_message = "The Zitadel masterkey must be exactly 32 characters."
  }
}

variable "default_org_name" {
  description = "Name of the initial Zitadel organization created on first start."
  type        = string
  default     = "Default"
  nullable    = false

  validation {
    condition     = length(trimspace(var.default_org_name)) > 0
    error_message = "The default organization name must not be empty."
  }
}

variable "initial_admin_username" {
  description = "Username of the initial Zitadel instance administrator created on first start."
  type        = string
  default     = "zitadel-admin"
  nullable    = false

  validation {
    condition     = can(regex("^[A-Za-z0-9._-]+$", var.initial_admin_username))
    error_message = "Give a username with letters, digits, dots, underscores, or hyphens only."
  }
}

variable "initial_admin_password" {
  description = "Optional initial password of the Zitadel instance administrator (applied only on first start). Must meet Zitadel complexity rules. When null, Terraform generates one."
  type        = string
  default     = null
  sensitive   = true

  validation {
    condition     = var.initial_admin_password == null ? true : length(var.initial_admin_password) >= 8
    error_message = "The initial administrator password must be at least 8 characters."
  }
}
