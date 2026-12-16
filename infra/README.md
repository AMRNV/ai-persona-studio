# Azure infrastructure

`main.bicep` creates everything on the Azure side (SFW only, ADR-0003):

| Resource | Purpose |
|---|---|
| Container Apps environment + `persona-web` | Blazor operator console. Scales to zero; sticky sessions for Blazor circuits |
| `persona-worker` | Background jobs (standing refresh now, the generation pipeline later) |
| Azure SQL, free offer | Serverless GP_S_Gen5_2, auto-pauses when the free allowance runs out, so it never bills past it. Entra-only authentication |
| Storage account | `sfw-media` container (private, user-delegation SAS) and the `generation-jobs` queue. Shared keys are disabled |
| Key Vault | All secrets (RBAC, purge protection) |
| User-assigned managed identity | The apps reach SQL, Storage and Key Vault without stored credentials |
| Log Analytics + Application Insights | Logs and telemetry |

NSFW media and NSFW text go to Amazon S3 (`ca-central-1`), which is created separately in AWS.

## First deploy

```bash
az login
az group create -n rg-persona-studio -l canadacentral
# Put your object ID in a local copy of main.bicepparam (don't commit it):
az ad signed-in-user show --query id -o tsv
az deployment group create -g rg-persona-studio -f infra/main.bicep -p infra/main.bicepparam
```

The first deploy runs placeholder images. CI builds the real images; pass them as `webImage` and `workerImage`.

## One-time steps after the first deploy

1. **Give the app identity a SQL user.** Connect to the `PersonaStudio` database as the Entra admin (Azure Portal query editor, or `sqlcmd -G`) and run:

   ```sql
   CREATE USER [persona-id-<suffix>] FROM EXTERNAL PROVIDER;
   ALTER ROLE db_datareader ADD MEMBER [persona-id-<suffix>];
   ALTER ROLE db_datawriter ADD MEMBER [persona-id-<suffix>];
   ALTER ROLE db_ddladmin  ADD MEMBER [persona-id-<suffix>]; -- only while migrations run from the app
   ```

2. **Apply migrations.** Either run once with `Database__MigrateOnStartup=true`, or generate an idempotent script and run it as the admin:

   ```bash
   dotnet ef migrations script --idempotent -p src/PersonaStudio.Infrastructure -s src/PersonaStudio.Web -o migrate.sql
   ```

3. **Add secrets to Key Vault.** Use `--` for `:` in names. The app reads these itself at start-up:

   | Secret name | What it is |
   |---|---|
   | `Operator--Email`, `Operator--InitialPassword` | The single operator account (2FA is set up at first login) |
   | `Storage--NsfwS3Bucket`, `Storage--NsfwS3AccessKey`, `Storage--NsfwS3SecretKey` | AWS IAM user limited to the NSFW bucket |
   | `ChatModels--Roles--PersonaChat--BaseUrl`, `...--Model`, `...--ApiKey` | LLM endpoint per role (ADR-0006) |
   | `Meta--AppSecret`, `Meta--VerifyToken` | Instagram webhook verification |
   | `registry-password` | Only if the images are in a private registry |

## Cost notes (CAD, rough)

- SQL: $0 within the free offer (100k vCore-seconds and 32 GB a month); it pauses rather than bills.
- Web: about $0 while scaled to zero. Billed per second while in use.
- Worker: one 0.25 vCPU replica that's always on comes to roughly $10–15 a month after the Container Apps free grant. Phase 2 moves it to queue-triggered scaling, or to a Container Apps Job on a schedule, so it can reach zero too.
- Log Analytics: pay per GB; 30-day retention.
