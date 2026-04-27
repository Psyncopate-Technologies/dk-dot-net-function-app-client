# DK Function App Client (Pattern B)

An Azure Function App demonstrating how to authenticate to Confluent Cloud Kafka using **Azure Managed Identity** (passwordless authentication).

## Overview

This pattern is suitable for:
- Any workload hosted on Azure compute (Function App, Container App, App Service, AKS, VM)
- Greenfield development where secret rotation overhead isn't justified
- Replacing existing Pattern A workloads after migrating to Azure

## What "Passwordless" Means

A User-Assigned Managed Identity (UAMI) attached to a Function App is a real Entra service principal with its own client ID. The difference is how the Function App proves its identity:

- **No shared secret** - Azure runs an Instance Metadata Service (IMDS) at `169.254.169.254` reachable only from inside the Function App sandbox
- **Platform-asserted identity** - The Azure.Identity SDK exchanges the platform assertion for a JWT signed by Entra
- **Automatic renewal** - Tokens are short-lived (~24h) and auto-renewed by the platform
- **Nothing to rotate** - No secrets to expire, deliver, or manage

## Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Azure Functions Core Tools v4](https://learn.microsoft.com/azure/azure-functions/functions-run-local)
- Azure subscription with a Function App
- User-Assigned Managed Identity (UAMI) attached to the Function App
- Confluent Cloud cluster with workload identity configured

## Project Structure

```
dk-fun-app-client/
├── DkFunctionAppMi.csproj       # Project file with NuGet dependencies
├── host.json                    # Azure Functions host configuration
├── local.settings.json          # Local development settings (gitignored)
├── Program.cs                   # Isolated worker bootstrap
├── KafkaProducerFunction.cs     # Timer-triggered Kafka producer
└── README.md                    # This file
```

## Configuration

### local.settings.json

Update the following values for your environment:

| Field | Description |
|-------|-------------|
| `BootstrapServers` | Confluent Cloud bootstrap server URL |
| `LogicalCluster` | Kafka cluster ID (lkc-*) |
| `IdentityPoolId` | Confluent identity pool ID (pool-*) |
| `Topic` | Target topic name |
| `AzureManagedIdentityClientId` | UAMI's client ID (Application ID) |

## One-Time Setup (Azure Admin)

1. **Create UAMI**: Azure Portal > Managed Identities > Create
   - Name: `dk-confluent-{env}-{workload}-uami`
   - Resource group: same as the Function App

2. **Attach to Function App**: Function App > Identity > User assigned > Add > select UAMI

3. **Copy Client ID**: Open UAMI's Overview blade > copy the Client ID

4. **Update Confluent Pool**: Add the UAMI's Client ID to `app_client_ids` in `terraform/live/<env>/workloads.json`:
   ```json
   "workload-name": {
     "app_client_ids": [
       "<existing-app-client-id>",
       "<UAMI-client-id>"
     ],
     ...
   }
   ```

5. **Apply Terraform**: `terragrunt apply` on the appropriate stack

## How It Works

1. Function App is triggered (timer, HTTP, queue, etc.)
2. `ManagedIdentityCredential` calls IMDS to get a platform assertion
3. Azure exchanges the assertion for a JWT signed by Entra
4. The JWT is passed to Confluent.Kafka via OAUTHBEARER SASL mechanism
5. Confluent identity pool validates the token claims and grants access

## Authentication Flow

```
┌─────────────────┐      ┌─────────────────┐      ┌─────────────────┐
│  Function App   │      │   Azure IMDS    │      │ Confluent Cloud │
│  (with UAMI)    │      │   + Entra ID    │      │                 │
└────────┬────────┘      └────────┬────────┘      └────────┬────────┘
         │                        │                        │
         │  GET /metadata/identity                         │
         │  (platform assertion)  │                        │
         │───────────────────────>│                        │
         │                        │                        │
         │  JWT (no secret needed)│                        │
         │<───────────────────────│                        │
         │                        │                        │
         │  SASL/OAUTHBEARER + JWT + extensions            │
         │─────────────────────────────────────────────────>│
         │                        │                        │
         │  Authenticated (pool filter matches)            │
         │<─────────────────────────────────────────────────│
```

## Running Locally

```bash
# 1. Update local.settings.json with your UAMI client ID

# 2. Login to Azure CLI (for local dev fallback)
az login

# 3. Start the function locally
func start
```

**Note**: `ManagedIdentityCredential` will fail locally (no IMDS). For local testing:
- Use `DefaultAzureCredential` which falls back to Azure CLI credentials
- Or use Pattern A (client secret) for local development

## Deploying to Azure

```bash
# Build and publish
func azure functionapp publish <function-app-name>
```

### Post-Deployment Checklist

1. Verify UAMI is attached: Function App > Identity > User assigned tab
2. Verify app settings include `AzureManagedIdentityClientId`
3. Verify UAMI's client ID is in Confluent pool's `app_client_ids`
4. Check function logs for successful Kafka connections

## Dependencies

| Package | Version | Purpose |
|---------|---------|---------|
| Microsoft.Azure.Functions.Worker | 1.22.0 | Isolated worker model |
| Microsoft.Azure.Functions.Worker.Sdk | 1.17.4 | Build tooling |
| Microsoft.Azure.Functions.Worker.Extensions.Timer | 4.3.1 | Timer trigger |
| Confluent.Kafka | 2.6.0 | Kafka client with OAUTHBEARER |
| Azure.Identity | 1.13.1 | Managed Identity credential |

## Troubleshooting

| Issue | Solution |
|-------|----------|
| `AzureManagedIdentityClientId is not set` | Add the setting to Function App Configuration |
| `ManagedIdentityCredential` fails locally | Use `DefaultAzureCredential` or Pattern A for local dev |
| `invalid_token` / `invalid issuer` | UAMI may be issuing v1 tokens; see FIC variant below |
| `SASL handshake failed` | Verify UAMI client ID is in Confluent pool's app_client_ids |

## v1 vs v2 Token Issue

User-Assigned Managed Identities may issue v1 tokens (`iss: https://sts.windows.net/<tid>/`). If your Confluent identity provider requires v2 tokens, you'll see authentication failures.

**Solution**: Use Federated Identity Credential (FIC) variant:
1. Create a workload Entra app registration with `accessTokenAcceptedVersion: 2`
2. Add a Federated Identity Credential pointing to the UAMI
3. Use `ClientAssertionCredential` instead of `ManagedIdentityCredential`

See the full documentation for FIC implementation details.

## Related Documentation

- [Azure Managed Identities](https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/overview)
- [Workload Identity Federation](https://learn.microsoft.com/entra/workload-id/workload-identity-federation)
- [Azure.Identity .NET reference](https://learn.microsoft.com/dotnet/api/overview/azure/identity-readme)
- [Confluent Cloud OAuth/OIDC](https://docs.confluent.io/cloud/current/security/authenticate/workload-identities/identity-providers/oauth/clients/configure-kafka-client.html)
