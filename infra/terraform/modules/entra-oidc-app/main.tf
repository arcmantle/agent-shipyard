# Optional Entra ID v2 app registration companion module for company deployments.
# Its outputs wire directly into the generic OIDC inputs of modules/logbook-incus.
# The scope ID and the role IDs match modules/logbook-backend so existing registrations can be reused.

data "azuread_client_config" "current" {}

locals {
  existing_app = var.existing_entra_client_id != null

  # The application ID of Microsoft Graph. It is the same in every tenant.
  microsoft_graph_client_id = "00000003-0000-0000-c000-000000000000"

  # An app registration with required assignment does not let users consent. Terraform does it for a new one.
  grant_admin_consent = coalesce(var.grant_admin_consent, !local.existing_app)

  site_redirect_uri = "https://${var.public_domain}/"
  cli_redirect_uri  = "http://127.0.0.1/callback"

  app_roles = {
    reader = { id = "d7515f52-8908-4f2d-b198-9abef697cd00", value = "Logbook.Reader", name = "Logbook Reader", description = "Can read Logbook data." }
    writer = { id = "53b85db7-4789-4a71-9e1b-6a4fc0871f5c", value = "Logbook.Writer", name = "Logbook Writer", description = "Can read and change Logbook project data, but not instructions." }
    admin  = { id = "7e8f467f-8d34-416e-9a54-4bb29c31be78", value = "Logbook.Admin", name = "Logbook Admin", description = "Can change all Logbook data, including instructions." }
  }

  tenant_id         = data.azuread_client_config.current.tenant_id
  application_id    = local.existing_app ? data.azuread_application.existing[0].id : azuread_application_registration.logbook[0].id
  client_id         = local.existing_app ? var.existing_entra_client_id : azuread_application_registration.logbook[0].client_id
  service_principal = local.existing_app ? one(data.azuread_service_principal.existing[*].object_id) : azuread_service_principal.logbook[0].object_id
}

data "azuread_application" "existing" {
  count     = local.existing_app ? 1 : 0
  client_id = var.existing_entra_client_id

  # Without these settings the apply succeeds and nobody can sign in.
  lifecycle {
    postcondition {
      condition     = contains(flatten(self.api[*].oauth2_permission_scopes[*].value), "access_as_user")
      error_message = "The existing app registration must expose the delegated scope access_as_user."
    }
    postcondition {
      condition     = contains(self.identifier_uris, "api://${var.existing_entra_client_id}")
      error_message = "The existing app registration must have the identifier URI api://<client ID>."
    }
    postcondition {
      condition     = try(self.api[0].requested_access_token_version == 2, false)
      error_message = "The existing app registration must issue v2 access tokens (api.requestedAccessTokenVersion = 2)."
    }
    postcondition {
      condition     = self.fallback_public_client_enabled
      error_message = "The existing app registration must allow public client flows, which the device-code fallback of the CLI needs."
    }
  }
}

data "azuread_service_principal" "existing" {
  count     = local.existing_app && (length(var.user_roles) > 0 || local.grant_admin_consent) ? 1 : 0
  client_id = var.existing_entra_client_id
}

resource "azuread_application_registration" "logbook" {
  count                          = local.existing_app ? 0 : 1
  display_name                   = var.name
  sign_in_audience               = "AzureADMyOrg"
  requested_access_token_version = 2
}

resource "azuread_application_owner" "logbook" {
  count           = local.existing_app ? 0 : 1
  application_id  = local.application_id
  owner_object_id = data.azuread_client_config.current.object_id
}

# Public client flows for CLI device-code fallback (--device-code).
resource "azuread_application_fallback_public_client" "logbook" {
  count          = local.existing_app ? 0 : 1
  application_id = local.application_id
  enabled        = true
}

resource "azuread_application_identifier_uri" "logbook" {
  count          = local.existing_app ? 0 : 1
  application_id = local.application_id
  identifier_uri = "api://${local.client_id}"
}

resource "azuread_application_permission_scope" "access_as_user" {
  count                      = local.existing_app ? 0 : 1
  application_id             = local.application_id
  scope_id                   = "0b0e2c7a-3f0b-4f43-9a1e-6a3d1c2f8e51"
  value                      = "access_as_user"
  type                       = "User"
  admin_consent_display_name = "Access Logbook"
  admin_consent_description  = "Access Logbook as the signed-in user."
  user_consent_display_name  = "Access Logbook"
  user_consent_description   = "Access Logbook as you."
}

resource "azuread_application_app_role" "logbook" {
  for_each             = local.app_roles
  application_id       = local.application_id
  role_id              = each.value.id
  value                = each.value.value
  display_name         = each.value.name
  description          = each.value.description
  allowed_member_types = ["User"]
}

# This resource owns the whole SPA redirect URI list. It keeps the URIs that an existing registration already has.
resource "azuread_application_redirect_uris" "site" {
  count          = !local.existing_app || var.manage_existing_redirect_uris ? 1 : 0
  application_id = local.application_id
  type           = "SPA"
  redirect_uris = distinct(concat(
    flatten(data.azuread_application.existing[*].single_page_application[*].redirect_uris),
    [local.site_redirect_uri],
  ))
}

# This resource owns the whole PublicClient redirect URI list for CLI PKCE loopback sign-in.
resource "azuread_application_redirect_uris" "cli" {
  count          = !local.existing_app || var.manage_existing_redirect_uris ? 1 : 0
  application_id = local.application_id
  type           = "PublicClient"
  redirect_uris = distinct(concat(
    flatten(data.azuread_application.existing[*].public_client[*].redirect_uris),
    [local.cli_redirect_uri],
  ))
}

resource "azuread_service_principal" "logbook" {
  count                        = local.existing_app ? 0 : 1
  client_id                    = local.client_id
  owners                       = [data.azuread_client_config.current.object_id]
  app_role_assignment_required = var.assignment_required
}

resource "azuread_app_role_assignment" "users" {
  for_each            = var.user_roles
  app_role_id         = azuread_application_app_role.logbook[each.value].role_id
  principal_object_id = each.key
  resource_object_id  = local.service_principal
}

# Tenant-wide admin consent. The app is its own client: the site and the CLI ask for its scope access_as_user.
resource "azuread_service_principal_delegated_permission_grant" "api" {
  count                                = local.grant_admin_consent ? 1 : 0
  service_principal_object_id          = local.service_principal
  resource_service_principal_object_id = local.service_principal
  claim_values                         = ["access_as_user"]

  depends_on = [azuread_application_permission_scope.access_as_user]
}

data "azuread_service_principal" "microsoft_graph" {
  count     = local.grant_admin_consent ? 1 : 0
  client_id = local.microsoft_graph_client_id
}

# The generic OIDC web and CLI clients also ask for these standard scopes.
resource "azuread_service_principal_delegated_permission_grant" "sign_in" {
  count                                = local.grant_admin_consent ? 1 : 0
  service_principal_object_id          = local.service_principal
  resource_service_principal_object_id = data.azuread_service_principal.microsoft_graph[0].object_id
  claim_values                         = ["openid", "profile", "email", "offline_access"]
}
