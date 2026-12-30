variable "name" {
  description = "Display name of the Entra ID app registration."
  type        = string
  default     = "logbook"

  validation {
    condition     = can(regex("^[a-zA-Z0-9][a-zA-Z0-9 ._-]{0,119}$", var.name))
    error_message = "Give a display name of 1-120 characters starting with a letter or digit."
  }
}

variable "public_domain" {
  description = "Public HTTPS host name of the hosted Logbook site, for example logbook.example.com. Used for the SPA redirect URI."
  type        = string

  validation {
    condition     = can(regex("^[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)+$", var.public_domain))
    error_message = "Give the host name only, without a scheme, port, or path."
  }
}

variable "existing_entra_client_id" {
  description = "Use this existing app registration instead of creating one. The module then manages its app roles, role assignments, and redirect URIs."
  type        = string
  default     = null
}

variable "manage_existing_redirect_uris" {
  description = "Add the SPA and CLI loopback redirect URIs to an existing app registration. Set false before the first apply when another Terraform state manages its redirect URIs."
  type        = bool
  default     = true
}

variable "grant_admin_consent" {
  description = "Grant tenant-wide admin consent for sign-in. It needs the Global Administrator role. Null grants it for a new app registration only."
  type        = bool
  default     = null
}

variable "user_roles" {
  description = "Entra user or group object IDs mapped to a Logbook app role: reader, writer, or admin. An assignment lets the user sign in when assignment_required is true. Tenant roles and Instance admin live in the control database. Groups need Entra ID P1."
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
