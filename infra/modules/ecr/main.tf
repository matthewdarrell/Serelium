resource "aws_ecr_repository" "app" {
  count = var.manage ? 1 : 0

  name                 = "budget-app"
  image_tag_mutability = "IMMUTABLE"

  #checkov:skip=CKV_AWS_136:AES256 is the repository default. A customer-managed key is about $1 per month and is not in the phase-1 cost estimate. Tags are immutable and scan-on-push is on.

  image_scanning_configuration {
    scan_on_push = true
  }

  encryption_configuration {
    encryption_type = "AES256"
  }
}

resource "aws_ecr_lifecycle_policy" "app" {
  count      = var.manage ? 1 : 0
  repository = aws_ecr_repository.app[0].name

  policy = jsonencode({
    rules = [
      {
        rulePriority = 1
        description  = "Keep the last 20 images."
        selection = {
          tagStatus   = "any"
          countType   = "imageCountMoreThan"
          countNumber = 20
        }
        action = {
          type = "expire"
        }
      }
    ]
  })
}

data "aws_ecr_repository" "app" {
  count = var.manage ? 0 : 1
  name  = "budget-app"
}
