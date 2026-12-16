output "log_group_name" {
  description = "App log group. budgetops logs tails this name."
  value       = aws_cloudwatch_log_group.app.name
}

output "log_group_arn" {
  description = "App log group ARN for the task and operator IAM policies."
  value       = aws_cloudwatch_log_group.app.arn
}

output "alerts_topic_arn" {
  description = "SNS topic that receives alarm notifications."
  value       = aws_sns_topic.alerts.arn
}

output "budget_name" {
  description = "Monthly AWS Budget name."
  value       = aws_budgets_budget.monthly.name
}
