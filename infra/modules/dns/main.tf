resource "aws_route53_zone" "this" {
  count = var.manage_zone ? 1 : 0
  name  = var.domain

  #checkov:skip=CKV2_AWS_38:DNSSEC and its KMS key are created only when enable_dnssec is true (full prod). The key is about $1 per month. Lean leaves DNSSEC off, so no DS record is required at the registrar.
  #checkov:skip=CKV2_AWS_39:Query logs are created only when enable_query_logs is true (full prod) and are kept 365 days. Lean leaves them off to avoid the ingest charge.

  tags = {
    Name = var.domain
  }
}

data "aws_route53_zone" "this" {
  count = var.manage_zone ? 0 : 1
  name  = var.domain
}

locals {
  zone_id = var.manage_zone ? aws_route53_zone.this[0].zone_id : data.aws_route53_zone.this[0].zone_id
}

resource "aws_acm_certificate" "app" {
  domain_name       = var.hostname
  validation_method = "DNS"

  lifecycle {
    create_before_destroy = true
  }

  tags = {
    Name = var.hostname
  }
}

resource "aws_route53_record" "cert_validation" {
  for_each = {
    for dvo in aws_acm_certificate.app.domain_validation_options : dvo.domain_name => {
      name   = dvo.resource_record_name
      record = dvo.resource_record_value
      type   = dvo.resource_record_type
    }
  }

  allow_overwrite = true
  zone_id         = local.zone_id
  name            = each.value.name
  type            = each.value.type
  ttl             = 60
  records         = [each.value.record]
}

resource "aws_acm_certificate_validation" "app" {
  certificate_arn         = aws_acm_certificate.app.arn
  validation_record_fqdns = [for record in aws_route53_record.cert_validation : record.fqdn]
}

resource "aws_route53_record" "dkim" {
  count = var.manage_ses_records ? length(var.dkim_tokens) : 0

  zone_id = local.zone_id
  name    = "${var.dkim_tokens[count.index]}._domainkey.${var.domain}"
  type    = "CNAME"
  ttl     = 600
  records = ["${var.dkim_tokens[count.index]}.dkim.amazonses.com"]
}

resource "aws_route53_record" "spf" {
  count = var.manage_ses_records ? 1 : 0

  zone_id = local.zone_id
  name    = var.domain
  type    = "TXT"
  ttl     = 600
  records = ["v=spf1 include:amazonses.com -all"]
}

resource "aws_route53_record" "dmarc" {
  count = var.manage_ses_records ? 1 : 0

  zone_id = local.zone_id
  name    = "_dmarc.${var.domain}"
  type    = "TXT"
  ttl     = 600
  records = ["v=DMARC1; p=quarantine; rua=mailto:${var.alert_email}; adkim=s; aspf=s"]
}

resource "aws_route53_record" "mail_from_mx" {
  count = var.manage_ses_records ? 1 : 0

  zone_id = local.zone_id
  name    = var.mail_from_domain
  type    = "MX"
  ttl     = 600
  records = ["10 feedback-smtp.${var.region}.amazonses.com"]
}

resource "aws_route53_record" "mail_from_spf" {
  count = var.manage_ses_records ? 1 : 0

  zone_id = local.zone_id
  name    = var.mail_from_domain
  type    = "TXT"
  ttl     = 600
  records = ["v=spf1 include:amazonses.com -all"]
}

data "aws_caller_identity" "current" {}
data "aws_partition" "current" {}

# DNSSEC signing keys are asymmetric. AWS does not support automatic rotation
# for ECC_NIST_P256 SIGN_VERIFY keys. Route 53 DNSSEC keys must live in us-east-1.
resource "aws_kms_key" "dnssec" {
  count                    = var.manage_zone && var.enable_dnssec ? 1 : 0
  description              = "DNSSEC signing key for ${var.domain}."
  customer_master_key_spec = "ECC_NIST_P256"
  key_usage                = "SIGN_VERIFY"
  deletion_window_in_days  = 7

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid       = "AllowAccountAdmin"
        Effect    = "Allow"
        Principal = { AWS = "arn:${data.aws_partition.current.partition}:iam::${data.aws_caller_identity.current.account_id}:root" }
        Action    = "kms:*"
        Resource  = "*"
      },
      {
        Sid       = "AllowRoute53Dnssec"
        Effect    = "Allow"
        Principal = { Service = "dnssec-route53.amazonaws.com" }
        Action = [
          "kms:DescribeKey",
          "kms:GetPublicKey",
          "kms:Sign",
        ]
        Resource = "*"
        Condition = {
          StringEquals = {
            "aws:SourceAccount" = data.aws_caller_identity.current.account_id
          }
          ArnLike = {
            "aws:SourceArn" = "arn:${data.aws_partition.current.partition}:route53:::hostedzone/*"
          }
        }
      },
    ]
  })

  #checkov:skip=CKV_AWS_7:DNSSEC requires an asymmetric SIGN_VERIFY key. AWS does not support automatic rotation for that key spec.
  #checkov:skip=CKV_AWS_33:The admin statement is the account root, which is required to keep the key manageable. The Route 53 statement is the dnssec service principal, constrained by source account.
}

resource "aws_route53_key_signing_key" "this" {
  count                      = var.manage_zone && var.enable_dnssec ? 1 : 0
  hosted_zone_id             = aws_route53_zone.this[0].id
  key_management_service_arn = aws_kms_key.dnssec[0].arn
  # KSK names allow letters, digits, and underscores. Dots in the domain become underscores.
  name = "budget_${replace(var.domain, ".", "_")}"
}

resource "aws_route53_hosted_zone_dnssec" "this" {
  count = var.manage_zone && var.enable_dnssec ? 1 : 0

  hosted_zone_id = aws_route53_key_signing_key.this[0].hosted_zone_id
}

resource "aws_cloudwatch_log_group" "dns_query" {
  count = var.manage_zone && var.enable_query_logs ? 1 : 0

  name              = "/aws/route53/${var.domain}"
  retention_in_days = 365

  #checkov:skip=CKV_AWS_158:A customer-managed key for query logs is about $1 per month and is not in the phase-1 cost estimate. Retention is one year.

  tags = {
    Name = "/aws/route53/${var.domain}"
  }
}

data "aws_iam_policy_document" "dns_query" {
  count = var.manage_zone && var.enable_query_logs ? 1 : 0

  statement {
    actions = [
      "logs:CreateLogStream",
      "logs:PutLogEvents",
    ]
    resources = ["${aws_cloudwatch_log_group.dns_query[0].arn}:*"]

    principals {
      type        = "Service"
      identifiers = ["route53.amazonaws.com"]
    }

    condition {
      test     = "StringEquals"
      variable = "aws:SourceAccount"
      values   = [data.aws_caller_identity.current.account_id]
    }

    condition {
      test     = "ArnLike"
      variable = "aws:SourceArn"
      values   = ["arn:${data.aws_partition.current.partition}:route53:::hostedzone/${aws_route53_zone.this[0].id}"]
    }
  }
}

resource "aws_cloudwatch_log_resource_policy" "dns_query" {
  count = var.manage_zone && var.enable_query_logs ? 1 : 0

  policy_name     = "budget-route53-query"
  policy_document = data.aws_iam_policy_document.dns_query[0].json
}

resource "aws_route53_query_log" "this" {
  count = var.manage_zone && var.enable_query_logs ? 1 : 0

  cloudwatch_log_group_arn = aws_cloudwatch_log_group.dns_query[0].arn
  zone_id                  = aws_route53_zone.this[0].zone_id

  depends_on = [aws_cloudwatch_log_resource_policy.dns_query]
}
