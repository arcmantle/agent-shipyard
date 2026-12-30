mock_provider "azuread" {
  override_during = plan

  mock_data "azuread_client_config" {
    defaults = {
      object_id = "00000000-0000-4000-8000-000000000005"
      tenant_id = "00000000-0000-4000-8000-000000000002"
    }
  }

  # An existing registration with every setting that sign-in needs, and existing redirect URIs from an earlier deployment.
  mock_data "azuread_application" {
    defaults = {
      id                             = "/applications/00000000-0000-4000-8000-000000000031"
      identifier_uris                = ["api://00000000-0000-4000-8000-000000000004"]
      fallback_public_client_enabled = true
      api = [{
        requested_access_token_version = 2
        oauth2_permission_scopes       = [{ value = "access_as_user" }]
      }]
      single_page_application = [{ redirect_uris = ["https://old.example.com/"] }]
      public_client           = [{ redirect_uris = ["http://localhost"] }]
    }
  }

  mock_data "azuread_service_principal" {
    defaults = {
      object_id = "00000000-0000-4000-8000-000000000032"
    }
  }

  mock_resource "azuread_application_registration" {
    defaults = {
      id        = "/applications/00000000-0000-4000-8000-000000000041"
      client_id = "00000000-0000-4000-8000-000000000003"
    }
  }

  mock_resource "azuread_service_principal" {
    defaults = {
      object_id = "00000000-0000-4000-8000-000000000042"
    }
  }
}

override_data {
  target          = data.azuread_service_principal.microsoft_graph
  override_during = plan
  values = {
    object_id = "00000000-0000-4000-8000-000000000061"
  }
}

variables {
  public_domain = "logbook.example.com"
}

run "entra_app_registration" {
  command = plan

  variables {
    user_roles = { "00000000-0000-4000-8000-000000000051" = "admin" }
  }

  assert {
    condition = (
      azuread_application_registration.logbook[0].requested_access_token_version == 2 &&
      azuread_application_registration.logbook[0].sign_in_audience == "AzureADMyOrg" &&
      azuread_application_permission_scope.access_as_user[0].value == "access_as_user" &&
      azuread_application_identifier_uri.logbook[0].identifier_uri == "api://00000000-0000-4000-8000-000000000003" &&
      azuread_application_fallback_public_client.logbook[0].enabled &&
      azuread_service_principal.logbook[0].app_role_assignment_required &&
      [for role in azuread_application_app_role.logbook : role.value] == ["Logbook.Admin", "Logbook.Reader", "Logbook.Writer"]
    )
    error_message = "The app registration must issue v2 tokens with the access_as_user scope, public client flows, required assignment, and the three roles."
  }

  assert {
    condition = (
      azuread_application_redirect_uris.site[0].type == "SPA" &&
      azuread_application_redirect_uris.site[0].redirect_uris == toset(["https://logbook.example.com/"]) &&
      azuread_application_redirect_uris.cli[0].type == "PublicClient" &&
      azuread_application_redirect_uris.cli[0].redirect_uris == toset(["http://127.0.0.1/callback"])
    )
    error_message = "The registration must configure the SPA redirect URI and the CLI PKCE loopback redirect URI."
  }

  assert {
    condition = (
      azuread_app_role_assignment.users["00000000-0000-4000-8000-000000000051"].app_role_id == "7e8f467f-8d34-416e-9a54-4bb29c31be78" &&
      azuread_app_role_assignment.users["00000000-0000-4000-8000-000000000051"].resource_object_id == "00000000-0000-4000-8000-000000000042"
    )
    error_message = "user_roles must assign the role of the app registration."
  }

  assert {
    condition = (
      azuread_service_principal_delegated_permission_grant.api[0].service_principal_object_id == "00000000-0000-4000-8000-000000000042" &&
      azuread_service_principal_delegated_permission_grant.api[0].resource_service_principal_object_id == "00000000-0000-4000-8000-000000000042" &&
      azuread_service_principal_delegated_permission_grant.api[0].claim_values == toset(["access_as_user"]) &&
      azuread_service_principal_delegated_permission_grant.api[0].user_object_id == null &&
      azuread_service_principal_delegated_permission_grant.sign_in[0].service_principal_object_id == "00000000-0000-4000-8000-000000000042" &&
      azuread_service_principal_delegated_permission_grant.sign_in[0].resource_service_principal_object_id == "00000000-0000-4000-8000-000000000061" &&
      azuread_service_principal_delegated_permission_grant.sign_in[0].claim_values == toset(["openid", "profile", "email", "offline_access"]) &&
      length(output.admin_consent_commands) == 0
    )
    error_message = "A new app registration must get tenant-wide consent for its own scope and the sign-in scopes."
  }

  assert {
    condition = (
      output.oidc_issuer == "https://login.microsoftonline.com/00000000-0000-4000-8000-000000000002/v2.0" &&
      output.oidc_client_id == "00000000-0000-4000-8000-000000000003" &&
      output.oidc_cli_client_id == "00000000-0000-4000-8000-000000000003" &&
      output.oidc_audience == "00000000-0000-4000-8000-000000000003" &&
      output.oidc_scopes == tolist(["openid", "profile", "email", "offline_access", "api://00000000-0000-4000-8000-000000000003/access_as_user"]) &&
      output.oidc_subject_claim == "oid" &&
      output.entra_client_id == "00000000-0000-4000-8000-000000000003" &&
      output.entra_tenant_id == "00000000-0000-4000-8000-000000000002"
    )
    error_message = "Generic OIDC outputs must match the Entra ID v2 contract expected by logbook-incus."
  }
}

run "consent_left_to_an_administrator" {
  command = plan

  variables {
    grant_admin_consent = false
  }

  assert {
    condition = (
      length(azuread_service_principal_delegated_permission_grant.api) == 0 &&
      length(azuread_service_principal_delegated_permission_grant.sign_in) == 0 &&
      output.admin_consent_commands == tolist([
        "az ad app permission grant --id 00000000-0000-4000-8000-000000000003 --api 00000000-0000-4000-8000-000000000003 --scope access_as_user",
        "az ad app permission grant --id 00000000-0000-4000-8000-000000000003 --api 00000003-0000-0000-c000-000000000000 --scope \"openid profile email offline_access\"",
      ])
    )
    error_message = "Without the grants, the module must say which commands an administrator runs."
  }
}

run "existing_app_registration" {
  command = plan

  variables {
    existing_entra_client_id = "00000000-0000-4000-8000-000000000004"
    user_roles               = { "00000000-0000-4000-8000-000000000051" = "writer" }
  }

  assert {
    condition = (
      length(azuread_application_registration.logbook) == 0 &&
      length(azuread_service_principal.logbook) == 0 &&
      alltrue([for role in azuread_application_app_role.logbook : role.application_id == "/applications/00000000-0000-4000-8000-000000000031"]) &&
      azuread_app_role_assignment.users["00000000-0000-4000-8000-000000000051"].resource_object_id == "00000000-0000-4000-8000-000000000032" &&
      output.oidc_client_id == "00000000-0000-4000-8000-000000000004" &&
      output.oidc_audience == "00000000-0000-4000-8000-000000000004" &&
      output.oidc_scopes == tolist(["openid", "profile", "email", "offline_access", "api://00000000-0000-4000-8000-000000000004/access_as_user"])
    )
    error_message = "With an existing app registration, the module must manage its app roles and assignments and output its OIDC values."
  }

  assert {
    condition = (
      azuread_application_redirect_uris.site[0].application_id == "/applications/00000000-0000-4000-8000-000000000031" &&
      azuread_application_redirect_uris.site[0].redirect_uris == toset(["https://old.example.com/", "https://logbook.example.com/"]) &&
      azuread_application_redirect_uris.cli[0].application_id == "/applications/00000000-0000-4000-8000-000000000031" &&
      azuread_application_redirect_uris.cli[0].redirect_uris == toset(["http://localhost", "http://127.0.0.1/callback"])
    )
    error_message = "The module must add the public domain and CLI loopback URI while keeping existing redirect URIs."
  }

  assert {
    condition = (
      length(azuread_service_principal_delegated_permission_grant.api) == 0 &&
      length(azuread_service_principal_delegated_permission_grant.sign_in) == 0 &&
      length(output.admin_consent_commands) == 2
    )
    error_message = "An existing registration may already have consent, so the module must not grant it unasked."
  }
}

run "existing_app_registration_with_consent" {
  command = plan

  variables {
    existing_entra_client_id      = "00000000-0000-4000-8000-000000000004"
    grant_admin_consent           = true
    manage_existing_redirect_uris = false
  }

  assert {
    condition = (
      azuread_service_principal_delegated_permission_grant.api[0].service_principal_object_id == "00000000-0000-4000-8000-000000000032" &&
      azuread_service_principal_delegated_permission_grant.sign_in[0].service_principal_object_id == "00000000-0000-4000-8000-000000000032" &&
      length(azuread_application_redirect_uris.site) == 0 &&
      length(azuread_application_redirect_uris.cli) == 0
    )
    error_message = "Consent and redirect URI management of an existing registration must be configurable."
  }
}

run "existing_app_registration_without_sign_in_settings_is_refused" {
  command = plan

  variables {
    existing_entra_client_id = "00000000-0000-4000-8000-000000000004"
  }

  override_data {
    target = data.azuread_application.existing
    values = {
      id                             = "/applications/00000000-0000-4000-8000-000000000031"
      identifier_uris                = []
      fallback_public_client_enabled = false
      api                            = []
      single_page_application        = []
      public_client                  = []
    }
  }

  expect_failures = [data.azuread_application.existing]
}

run "public_domain_with_scheme_is_refused" {
  command = plan

  variables {
    public_domain = "https://logbook.example.com"
  }

  expect_failures = [var.public_domain]
}

run "unknown_role_is_refused" {
  command = plan

  variables {
    user_roles = { "00000000-0000-4000-8000-000000000051" = "owner" }
  }

  expect_failures = [var.user_roles]
}
