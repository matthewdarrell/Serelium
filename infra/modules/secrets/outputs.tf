locals {
  # Iterate the resources that exist. A count of zero must not index [0].
  value_from = merge(
    {
      for pair in setproduct(aws_secretsmanager_secret.app[*].arn, local.json_keys) :
      pair[1] => "${pair[0]}:${pair[1]}::"
    },
    {
      for name, secret in aws_secretsmanager_secret.split : name => secret.arn
    }
  )

  iam_arns = concat(
    aws_secretsmanager_secret.app[*].arn,
    [for secret in aws_secretsmanager_secret.split : secret.arn]
  )
}

output "value_from" {
  description = "ECS valueFrom strings keyed by database, stripe-secret, stripe-webhook, and admin-bootstrap. Lean values are secret-arn:json-key::. Full values are the bare secret ARN. IAM must not use the JSON-key suffix."
  value       = local.value_from
}

output "iam_arns" {
  description = "Bare Secrets Manager ARNs. One ARN in lean, four in full. Never the JSON-key suffix."
  value       = local.iam_arns
}

output "names" {
  description = "Secret names. Lean is app. Full is the four container names."
  value = merge(
    { for secret in aws_secretsmanager_secret.app : "app" => secret.name },
    { for name, secret in aws_secretsmanager_secret.split : name => secret.name }
  )
}
