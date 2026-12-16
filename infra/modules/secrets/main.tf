# Containers only. There is no aws_secretsmanager_secret_version in this
# module, so secret strings are not written to Terraform state. Set values
# with `budgetops secrets set`. The RDS master password is a separate secret
# that RDS creates via manage_master_user_password.

locals {
  secret_names = [
    "database",
    "stripe-secret",
    "stripe-webhook",
    "admin-bootstrap",
  ]
}

resource "aws_secretsmanager_secret" "app" {
  for_each = toset(local.secret_names)

  name                    = "${var.name_prefix}/${each.key}"
  description             = "Value is set with budgetops secrets set ${each.key}. Terraform stores no secret version."
  recovery_window_in_days = var.recovery_window_in_days

  #checkov:skip=CKV_AWS_149:AWS-managed secretsmanager encryption. A customer-managed key is about $1 per month per environment and is not in the phase-1 cost estimate.
  #checkov:skip=CKV2_AWS_57:These values are not AWS-generated. Stripe keys, the webhook secret, the bootstrap password, and the composed connection string are rotated with budgetops secrets set. RDS rotates its own master password.
}
