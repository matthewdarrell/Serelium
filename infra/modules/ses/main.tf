resource "aws_ses_domain_identity" "this" {
  count  = var.manage ? 1 : 0
  domain = var.domain
}

resource "aws_ses_domain_dkim" "this" {
  count  = var.manage ? 1 : 0
  domain = aws_ses_domain_identity.this[0].domain
}

resource "aws_ses_domain_mail_from" "this" {
  count            = var.manage ? 1 : 0
  domain           = aws_ses_domain_identity.this[0].domain
  mail_from_domain = "mail.${var.domain}"
}

data "aws_ses_domain_identity" "this" {
  count  = var.manage ? 0 : 1
  domain = var.domain
}

locals {
  identity_arn = var.manage ? aws_ses_domain_identity.this[0].arn : data.aws_ses_domain_identity.this[0].arn
}
