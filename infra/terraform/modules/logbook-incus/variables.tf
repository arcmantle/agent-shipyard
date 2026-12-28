variable "name" {
  description = "Prefix for the instance names and the app registration name."
  type        = string
  default     = "logbook"

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{1,20}$", var.name))
    error_message = "The name must be 2-21 lowercase letters, digits, or hyphens, and start with a letter."
  }
}

variable "public_domain" {
  description = "Public HTTPS host name of the site, for example logbook.example.com. A reverse proxy must serve it."
  type        = string

  validation {
    condition     = can(regex("^[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)+$", var.public_domain))
    error_message = "Give the host name only, without a scheme, port, or path."
  }
}

variable "api_image" {
  description = "Logbook API image by digest, with its registry host: ghcr.io/arcmantle/logbook-api@sha256:<digest>. It must support database passwords, --setup-only, and the control database (CONTROL_DATABASE_URL)."
  type        = string

  validation {
    condition     = can(regex("^[^/]+/[^@]+@sha256:[0-9a-f]{64}$", var.api_image))
    error_message = "Give a digest reference with its registry host, for example ghcr.io/arcmantle/logbook-api@sha256:<digest>."
  }
}

variable "registry_remote" {
  description = "Name of the provider remote (protocol oci) of the registry host of api_image."
  type        = string
  default     = "ghcr"
}

variable "database_client_image" {
  description = "PostgreSQL 16 OCI image that creates the databases. It needs psql, pg_isready, and createdb."
  type        = string
  default     = "docker.io/library/postgres:16-alpine"

  validation {
    condition     = can(regex("^[^/]+/.+$", var.database_client_image))
    error_message = "Give the image with its registry host, for example docker.io/library/postgres:16-alpine."
  }
}

variable "database_client_registry_remote" {
  description = "Name of the provider remote (protocol oci) of the registry host of database_client_image."
  type        = string
  default     = "docker"
}

variable "ipv4_address" {
  description = "Static IPv4 address of the API. It must be in the subnet of the network and outside its DHCP range."
  type        = string

  validation {
    condition     = can(cidrnetmask("${var.ipv4_address}/32"))
    error_message = "Give one IPv4 address without a prefix length."
  }
}

variable "network" {
  description = "Managed Incus bridge network of the instances. They reach PostgreSQL over it without TLS, so it must be private."
  type        = string
  default     = "incusbr0"
}

variable "database_host" {
  description = "Address of the PostgreSQL 16 server on the network, for example the host output of the incus-postgres module."
  type        = string
}

variable "database_port" {
  type    = number
  default = 5432
}

variable "control_database_name" {
  description = "Database of the users, tenants, memberships, and roles. Give a name that no database has, or that of the control database that Logbook already uses: an existing database is used as it is, and the setup does not reliably refuse the database of another application. Never give a dedicated tenant database or the data database. A new name does not rename or move data."
  type        = string
  default     = "agent_logbook_control"
  nullable    = false

  validation {
    condition     = can(regex("^[a-z_][a-z0-9_-]{0,62}$", var.control_database_name)) && !contains(["postgres", "template0", "template1"], var.control_database_name)
    error_message = "Give 1-63 lowercase letters, digits, underscores, or hyphens, starting with a letter or underscore, and no database of the PostgreSQL server."
  }
}

variable "data_database_name" {
  description = "Shared data database of the tenants. Dedicated tenant databases are not set here: they default to agent_logbook_tenant_<slug>. Give a name that no database has, or that of the data database that Logbook already uses: an existing database is used as it is, and the setup does not reliably refuse the database of another application. Never give a dedicated tenant database or the control database. A new name does not rename or move data."
  type        = string
  default     = "agent_logbook_data"
  nullable    = false

  validation {
    condition     = can(regex("^[a-z_][a-z0-9_-]{0,62}$", var.data_database_name)) && !contains(["postgres", "template0", "template1"], var.data_database_name)
    error_message = "Give 1-63 lowercase letters, digits, underscores, or hyphens, starting with a letter or underscore, and no database of the PostgreSQL server."
  }

  validation {
    condition     = var.data_database_name != var.control_database_name
    error_message = "The control database and the data database must be different."
  }
}

variable "database_admin_username" {
  description = "PostgreSQL superuser that creates the databases and runs the database setup. The API never gets it."
  type        = string
  default     = "postgres"

  validation {
    condition     = can(regex("^[a-z][a-z0-9_-]{0,62}$", var.database_admin_username)) && !startswith(var.database_admin_username, "pg_")
    error_message = "The API accepts only lowercase role names that do not start with pg_."
  }
}

variable "database_admin_password" {
  type      = string
  sensitive = true
}

variable "existing_entra_client_id" {
  description = "Use this existing app registration instead of creating one. The module then manages its app roles, role assignments, and SPA redirect URIs."
  type        = string
  default     = null
}

variable "manage_existing_redirect_uris" {
  description = "Add the SPA redirect URI to an existing app registration. Set false before the first apply when another Terraform state manages its SPA redirect URIs."
  type        = bool
  default     = true
}

variable "grant_admin_consent" {
  description = "Grant tenant-wide admin consent for sign-in. It needs the Global Administrator role. Null grants it for a new app registration only."
  type        = bool
  default     = null
}

variable "user_roles" {
  description = "Entra user or group object IDs mapped to a Logbook app role: reader, writer, or admin. An assignment lets the user sign in. Only admin (the instance admin) changes what the API allows: tenant roles are in the control database. Groups need Entra ID P1."
  type        = map(string)
  default     = {}

  validation {
    condition     = alltrue([for role in values(var.user_roles) : contains(["reader", "writer", "admin"], role)])
    error_message = "Each role must be reader, writer, or admin."
  }
}

variable "assignment_required" {
  description = "Allow only users with a role assignment to sign in."
  type        = bool
  default     = true
}
