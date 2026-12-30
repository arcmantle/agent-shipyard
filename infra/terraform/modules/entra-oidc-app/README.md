# entra-oidc-app

Optional standalone companion module that creates (or attaches to) an Entra ID v2 app registration for company deployments of Agent Logbook and outputs generic OIDC values compatible with [modules/logbook-incus](../logbook-incus).

Self-hosted deployments without Azure should use [modules/zitadel-incus](../zitadel-incus) (or any other OIDC broker) instead.

## Example Usage With `logbook-incus`

```hcl
provider "azuread" {
  tenant_id = var.entra_tenant_id
}

module "entra_oidc" {
  source = "../../modules/entra-oidc-app"

  public_domain = var.public_domain
  user_roles    = var.user_roles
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

  oidc_issuer           = module.entra_oidc.oidc_issuer
  oidc_client_id        = module.entra_oidc.oidc_client_id
  oidc_cli_client_id    = module.entra_oidc.oidc_cli_client_id
  oidc_audience         = module.entra_oidc.oidc_audience
  oidc_scopes           = module.entra_oidc.oidc_scopes
  oidc_subject_claim    = module.entra_oidc.oidc_subject_claim
  access_approval_mode  = "auto"
  bootstrap_admin_email = "admin@company.example"
}
```
