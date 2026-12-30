variable "name" {
  description = "Prefix for the instance names."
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

variable "oidc_issuer" {
  description = "HTTPS OIDC issuer URL (for example https://auth.example.com or https://login.microsoftonline.com/<tenant-id>/v2.0)."
  type        = string

  validation {
    condition     = can(regex("^https://[^\\s?#]+$", var.oidc_issuer))
    error_message = "Give an HTTPS OIDC issuer URL without whitespace, query string, or fragment."
  }
}

variable "oidc_client_id" {
  description = "OIDC client ID advertised for hosted web sign-in (and CLI sign-in when oidc_cli_client_id is not set)."
  type        = string

  validation {
    condition     = can(regex("^\\S+$", var.oidc_client_id))
    error_message = "Give a non-empty OIDC client ID without whitespace."
  }
}

variable "oidc_cli_client_id" {
  description = "Optional separate OIDC client ID advertised for CLI sign-in. Falls back to oidc_client_id when null."
  type        = string
  default     = null

  validation {
    condition     = var.oidc_cli_client_id == null || can(regex("^\\S+$", var.oidc_cli_client_id))
    error_message = "Give a non-empty OIDC CLI client ID without whitespace, or null."
  }
}

variable "oidc_audience" {
  description = "Expected JWT audience (aud) validated by the production API."
  type        = string

  validation {
    condition     = can(regex("^\\S+$", var.oidc_audience))
    error_message = "Give a non-empty OIDC audience without whitespace."
  }
}

variable "oidc_scopes" {
  description = "OIDC scopes advertised in /.well-known/agent-logbook and passed to the API as space-separated OIDC_SCOPES."
  type        = list(string)
  default     = ["openid", "profile", "email", "offline_access"]
  nullable    = false

  validation {
    condition     = length(var.oidc_scopes) > 0 && alltrue([for scope in var.oidc_scopes : can(regex("^\\S+$", scope))])
    error_message = "Give at least one non-empty OIDC scope without whitespace."
  }
}

variable "oidc_subject_claim" {
  description = "Optional JWT claim name used as the external subject identity. Defaults to sub in the API; set to \"oid\" for Entra ID v2."
  type        = string
  default     = null

  validation {
    condition     = var.oidc_subject_claim == null || can(regex("^\\S+$", var.oidc_subject_claim))
    error_message = "Give a non-empty JWT claim name without whitespace, or null."
  }
}

variable "access_approval_mode" {
  description = "Whether first-time authenticated users require Instance admin approval (\"required\") or auto-approve (\"auto\")."
  type        = string
  default     = "required"
  nullable    = false

  validation {
    condition     = contains(["required", "auto"], var.access_approval_mode)
    error_message = "access_approval_mode must be \"required\" or \"auto\"."
  }
}

variable "bootstrap_admin_email" {
  description = "Optional verified email address seeded as an Instance admin and auto-approved on sign-in."
  type        = string
  default     = null

  validation {
    condition     = var.bootstrap_admin_email == null || can(regex("^[^\\s@]+@[^\\s@]+\\.[^\\s@]+$", var.bootstrap_admin_email))
    error_message = "Give a valid email address without whitespace, or null."
  }
}

variable "bootstrap_admin_subject" {
  description = "Optional external subject identity (sub or configured oidc_subject_claim) seeded as an Instance admin and auto-approved on sign-in."
  type        = string
  default     = null

  validation {
    condition     = var.bootstrap_admin_subject == null || can(regex("^\\S+$", var.bootstrap_admin_subject))
    error_message = "Give a non-empty external subject identity without whitespace, or null."
  }
}
