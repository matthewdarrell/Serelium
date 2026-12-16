output "cluster_name" {
  description = "ECS cluster name. budgetops refuses a cluster that does not match this for --env."
  value       = aws_ecs_cluster.this.name
}

output "service_name" {
  description = "ECS service name."
  value       = aws_ecs_service.web.name
}

output "web_task_family" {
  description = "Web task definition family."
  value       = aws_ecs_task_definition.web.family
}

output "migrate_task_family" {
  description = "One-off migrate task definition family."
  value       = aws_ecs_task_definition.migrate.family
}

output "execution_role_arn" {
  description = "Task execution role ARN."
  value       = aws_iam_role.execution.arn
}

output "task_role_arn" {
  description = "Task role ARN."
  value       = aws_iam_role.task.arn
}

output "operator_role_arn" {
  description = "Role an operator profile assumes before running budgetops."
  value       = aws_iam_role.operator.arn
}
