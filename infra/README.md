# Azure infrastructure

`main.bicep` creates everything on the Azure side (SFW only, ADR-0003):

| Resource | Purpose |
|---|---|
| Container Apps environment + `persona-web` | Blazor operator console. Scales to zero; sticky sessions for Blazor circuits |
| `persona-worker` | Background jobs: the generation pipeline, file purge and standing refresh |
| Azure SQL, free offer | Serverless GP_S_Gen5_2, auto-pauses when the free allowance runs out, so it never bills past it. It also pauses after an hour idle: nothing polls it while the app is idle (the worker waits on the `generation-jobs` storage queue). Entra-only authentication |
| Storage account | `sfw-media` container (private, user-delegation SAS) and the `generation-jobs` queue. Shared keys are disabled |
| Key Vault | All secrets (RBAC, purge protection), and the `dataprotection` key that wraps the sign-in cookie keys (stored in the `dataprotection` blob container) |
| User-assigned managed identity | The apps reach SQL, Storage and Key Vault without stored credentials |
| Log Analytics + Application Insights | Logs and telemetry |

NSFW media and NSFW text go to Amazon S3 (`ca-central-1`), which is created separately in AWS (below).

## AWS: the NSFW bucket

Created 2026-12-18: **`persona-studio-nsfw-c0fa5407`** in `ca-central-1`.

| Setting | Value |
|---|---|
| Block Public Access | All four on |
| Default encryption | SSE-S3 (AES-256) with bucket key |
| Object ownership | Bucket owner enforced (ACLs off) |
| Versioning | On (PRD §13.3), old versions expire after 30 days |

To recreate it:

```bash
B=persona-studio-nsfw-$(openssl rand -hex 4)
aws s3api create-bucket --bucket $B --region ca-central-1 --create-bucket-configuration LocationConstraint=ca-central-1 --object-ownership BucketOwnerEnforced
aws s3api put-public-access-block --bucket $B --public-access-block-configuration BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true
aws s3api put-bucket-encryption --bucket $B --server-side-encryption-configuration '{"Rules":[{"ApplyServerSideEncryptionByDefault":{"SSEAlgorithm":"AES256"},"BucketKeyEnabled":true}]}'
```

**Versioning** is on, with a lifecycle rule that expires old versions; without it, files the engine deletes (rejected images after 30 days, replaced captions) would stay in old versions for ever:

```bash
aws s3api put-bucket-versioning --bucket $B --versioning-configuration Status=Enabled
aws s3api put-bucket-lifecycle-configuration --bucket $B --lifecycle-configuration '{"Rules":[{"ID":"expire-old-versions","Status":"Enabled","Filter":{},"NoncurrentVersionExpiration":{"NoncurrentDays":30},"AbortIncompleteMultipartUpload":{"DaysAfterInitiation":1}},{"ID":"expire-gpu-jobs","Status":"Enabled","Filter":{"Prefix":"sagemaker/"},"Expiration":{"Days":7}}]}'
```

`expire-gpu-jobs` clears GPU job inputs and results (`sagemaker/`) after 7 days; the engine has read them long before. The GPU worker is in [`aws/README.md`](aws/README.md).

**App credentials.** The app gets its own IAM user limited to this bucket (PRD §13.3): never the admin user used to create it. Policy:

```json
{
  "Version": "2012-10-17",
  "Statement": [
    { "Effect": "Allow", "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"], "Resource": "arn:aws:s3:::persona-studio-nsfw-c0fa5407/*" },
    { "Effect": "Allow", "Action": "s3:ListBucket", "Resource": "arn:aws:s3:::persona-studio-nsfw-c0fa5407" }
  ]
}
```

Its access key goes into Key Vault as `Storage--NsfwS3AccessKey` / `Storage--NsfwS3SecretKey`, with `Storage--NsfwS3Bucket` set to the bucket name. Presigned URLs are signed with this key, so the GPU job and the browser need no AWS credentials of their own.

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

2. **Migrations** run when the web app starts (`Database__MigrateOnStartup=true` in `main.bicep`). To run them by hand instead, set it to false and generate an idempotent script and run it as the admin:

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
