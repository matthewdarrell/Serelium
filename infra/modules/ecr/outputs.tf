output "repository_url" {
  description = "Registry URL used as the image prefix. budgetops pushes git SHA tags here."
  value       = var.manage ? aws_ecr_repository.app[0].repository_url : data.aws_ecr_repository.app[0].repository_url
}

output "repository_arn" {
  description = "Repository ARN for the task execution role and the operator push policy."
  value       = var.manage ? aws_ecr_repository.app[0].arn : data.aws_ecr_repository.app[0].arn
}

output "repository_name" {
  description = "Repository name. Always budget-app."
  value       = "budget-app"
}
