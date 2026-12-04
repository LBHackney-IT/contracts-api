# INSTRUCTIONS:
# 1) ENSURE YOU POPULATE THE LOCALS
# 2) ENSURE YOU REPLACE ALL INPUT PARAMETERS, THAT CURRENTLY STATE 'ENTER VALUE', WITH VALID VALUES
# 3) YOUR CODE WOULD NOT COMPILE IF STEP NUMBER 2 IS NOT PERFORMED!
# 4) ENSURE YOU CREATE A BUCKET FOR YOUR STATE FILE AND YOU ADD THE NAME BELOW - MAINTAINING THE STATE OF THE INFRASTRUCTURE YOU CREATE IS ESSENTIAL - FOR APIS, THE BUCKETS ALREADY EXIST
# 5) THE VALUES OF THE COMMON COMPONENTS THAT YOU WILL NEED ARE PROVIDED IN THE COMMENTS
# 6) IF ADDITIONAL RESOURCES ARE REQUIRED BY YOUR API, ADD THEM TO THIS FILE
# 7) ENSURE THIS FILE IS PLACED WITHIN A 'terraform' FOLDER LOCATED AT THE ROOT PROJECT DIRECTORY

terraform {
  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 5.0"
    }
  }
}

provider "aws" {
  region = "eu-west-2"
}

provider "aws" {
  alias  = "auth_account"
  region = "eu-west-2"

  # TODO: perhaps, this role ought to be pulled from some global environment variable rather than be copied repeadedly across repos?
  # Then here you'd be able to pull it from ssm. Maybe... the question is in timing... will the ssm pull be allowed 1st, or will the assume happen 1st?
  assume_role {
    role_arn = "arn:aws:iam::859159924354:role/hackney-central-auth-development-apis-m2m-guest-deployer"
  }
}
data "aws_caller_identity" "current" {}
data "aws_region" "current" {}

locals {
   parameter_store = "arn:aws:ssm:${data.aws_region.current.name}:${data.aws_caller_identity.current.account_id}:parameter"
    default_tags = {
        Name              = "contracts-api-${var.environment_name}"
        Environment       = var.environment_name
        terraform-managed = true
        project_name      = var.project_name
    }
}

terraform {
  backend "s3" {
    bucket  = "terraform-state-housing-development"
    encrypt = true
    region  = "eu-west-2"
    key     = "services/contracts-api/state"
  }
}

resource "aws_sns_topic" "contracts" {
    name                        = "contracts.fifo"
    fifo_topic                  = true
    content_based_deduplication = true
    kms_master_key_id           = "alias/aws/sns"
}

resource "aws_ssm_parameter" "contracts_sns_arn" {
    name  = "/sns-topic/development/contracts/arn"
    type  = "String"
    value = aws_sns_topic.contracts.arn
}

# Group document read by AddHackneyAuthorization("/api-access/contracts-api").
# The PATCH contract endpoint allows user tokens whose groups are listed under "bta-all-users".
resource "aws_ssm_parameter" "authorization_groups" {
    name  = "/api-access/contracts-api"
    type  = "String"
    value = jsonencode({
        "bta-all-users" = ["bta-all-users", "bta-contract-approvers"]
    })
}

module "contracts_api_cloudwatch_dashboard" {
    source              = "github.com/LBHackney-IT/aws-hackney-common-terraform.git//modules/cloudwatch/dashboards/api-dashboard"
    environment_name    = var.environment_name
    api_name            = "contracts-api"
    sns_topic_name      = aws_sns_topic.contracts.name
    dynamodb_table_name = aws_dynamodb_table.contractsapi_dynamodb_table.name
    include_sns_widget  = false
}

data "aws_ssm_parameter" "cloudwatch_topic_arn" {
    name = "/housing-tl/${var.environment_name}/cloudwatch-alarms-topic-arn"
}

module "api-alarm" {
    source           = "github.com/LBHackney-IT/aws-hackney-common-terraform.git//modules/cloudwatch/api-alarm"
    environment_name = var.environment_name
    api_name         = "contracts-api"
    alarm_period     = "300"
    error_threshold  = "1"
    sns_topic_arn    = data.aws_ssm_parameter.cloudwatch_topic_arn.value
}

module "contracts_api_resource_server" {
  source = "github.com/LBHackney-IT/api-gateway-lambda-authorizer.git//terraform/modules/cognito-m2m-resource-server?ref=main"

  providers = {
    aws.authorizer_account = aws.auth_account
  }

  api_name         = "Contracts API"
  logical_api_name = "contracts-api"

  scopes = [
    {
      name        = "create-contract.write"
      description = "Create a new contract"
    }
  ]
}

output "contracts_api_scopes" {
    description = "Fully qualified Cognito M2M scopes for Contracts API."
    value       = module.contracts_api_resource_server.fully_qualified_scopes
}

# Smoke-test M2M client for calling Contracts API from a laptop.
# The module requires an existing IAM role in the application account, so we reuse this API's Lambda role.
data "aws_lambda_function" "contracts_api_lambda" {
    function_name = "contracts-api-development"
}

locals {
    role_arn_parts   = split("/", data.aws_lambda_function.contracts_api_lambda.role)
    lambda_role_name = element(local.role_arn_parts, length(local.role_arn_parts) - 1)
}

module "caller_app_m2m_client" {
    source = "github.com/LBHackney-IT/api-gateway-lambda-authorizer.git//terraform/modules/cognito-m2m-app-client?ref=main"

    providers = {
        aws.application_account = aws
        aws.authorizer_account  = aws.auth_account
    }

    application_name          = "app-running-locally-on-laptop"
    application_iam_role_name = local.lambda_role_name
    defer_app_client_creation = false

    requested_scopes = [
        {
            logical_api_name = "contracts-api"
            endpoint_name    = "create-contract"
            access_types     = ["write"]
        }
    ]

    depends_on = [
        module.contracts_api_resource_server
    ]

    tags = {
        Application = "Caller of Contracts API"
        TeamEmail   = "test@hackney.gov.uk"
        Environment = "development"
    }
}

output "caller_app_m2m_secret_arn" {
    description = "Secrets Manager ARN for the local M2M client credentials."
    value       = module.caller_app_m2m_client.secret_arn
}

output "caller_app_m2m_token_endpoint_url" {
    description = "Cognito M2M OAuth token endpoint URL."
    value       = module.caller_app_m2m_client.token_endpoint_url
}
