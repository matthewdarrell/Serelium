# Containers only. There is no aws_secretsmanager_secret_version in this
# module, so secret strings are not written to Terraform state. Set values
# with `budgetops secrets set`. The RDS master password is a separate secret
# that RDS creates via manage_master_user_password. It is not one of these keys.

locals {
  json_keys = [
    "database",
    "stripe-secret",
    "stripe-webhook",
    "admin-bootstrap",
    "data-encryption",
  ]
}

resource "aws_secretsmanager_secret" "app" {
  count = var.consolidated ? 1 : 0

  name                    = "${var.name_prefix}/app"
  description             = "JSON object with keys database, stripe-secret, stripe-webhook, admin-bootstrap, and data-encryption. budgetops secrets set app replaces the whole document. Terraform stores no secret version."
  recovery_window_in_days = var.recovery_window_in_days

  #checkov:skip=CKV_AWS_149:AWS-managed secretsmanager encryption. A customer-managed key is about $1 per month and is left out of the lean launch profile.
  #checkov:skip=CKV2_AWS_57:The JSON is not AWS-generated. budgetops secrets set app replaces the whole document. RDS rotates its own master password in a separate secret.
}

resource "aws_secretsmanager_secret" "split" {
  for_each = var.consolidated ? toset([]) : toset(local.json_keys)

  name                    = "${var.name_prefix}/${each.key}"
  description             = "Value is set with budgetops secrets set ${each.key}. Terraform stores no secret version."
  recovery_window_in_days = var.recovery_window_in_days

  #checkov:skip=CKV_AWS_149:AWS-managed secretsmanager encryption. A customer-managed key is about $1 per month and is left out of the lean launch profile.
  #checkov:skip=CKV2_AWS_57:These values are not AWS-generated. Stripe keys, the webhook secret, the bootstrap password, and the composed connection string are rotated with budgetops secrets set. RDS rotates its own master password.
}
