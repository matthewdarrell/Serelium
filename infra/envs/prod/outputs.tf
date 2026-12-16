output "cluster_name" {
  description = "ECS cluster. budgetops expects budget-prod-cluster."
  value       = module.ecs.cluster_name
}

output "service_name" {
  description = "ECS service. budgetops expects budget-prod-web."
  value       = module.ecs.service_name
}

output "web_task_family" {
  description = "Web task definition family."
  value       = module.ecs.web_task_family
}

output "migrate_task_family" {
  description = "Migrate task definition family."
  value       = module.ecs.migrate_task_family
}

output "log_group_name" {
  description = "CloudWatch log group budgetops tails."
  value       = module.observability.log_group_name
}

output "rds_instance_identifier" {
  description = "RDS instance identifier."
  value       = module.rds.instance_identifier
}

output "rds_master_user_secret_arn" {
  description = "RDS-managed master password secret. The password is not an output."
  value       = module.rds.master_user_secret_arn
}

output "rds_endpoint" {
  description = "Database hostname for the connection string."
  value       = module.rds.endpoint
}

output "ecr_repository_url" {
  description = "Shared ECR repository URL."
  value       = module.ecr.repository_url
}

output "secret_arns" {
  description = "Bare app secret ARNs. Lean is one JSON secret. Full is four containers. Values are not in state."
  value       = module.secrets.iam_arns
}

output "app_subnet_ids" {
  description = "Subnets the migrate task uses."
  value       = module.network.app_subnet_ids
}

output "app_security_group_id" {
  description = "Security group the migrate task uses."
  value       = module.network.app_security_group_id
}

output "operator_role_arn" {
  description = "Role the prod AWS profile assumes."
  value       = module.ecs.operator_role_arn
}

output "public_url" {
  description = "Public prod URL."
  value       = local.public_base_url
}

output "name_servers" {
  description = "Registrar delegation for the hosted zone."
  value       = module.dns.name_servers
}

output "name_prefix" {
  description = "Resource name prefix."
  value       = local.name_prefix
}
