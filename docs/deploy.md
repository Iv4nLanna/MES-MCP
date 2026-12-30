# Deploying a public demo

> **Status: deploy-ready, not deployed.** The images, the `images` workflow and the single-container demo mode are
> tested locally (the demo mode also has an integration test). The cloud commands below have **not** been run by the
> author of these files; check them against your subscription before use. They create resources that cost money.

## The free option: a static demo on GitHub Pages

The [`demo`](../.github/workflows/demo.yml) workflow starts the stack, records every answer the dashboard needs and publishes the result as a static site. There is no server, no database, no key and no AI model behind it, so it costs nothing and cannot be abused. Visitors follow the story in Portuguese or English and make the decision themselves: approve or reject.

1. Once: **Settings > Pages > Source: GitHub Actions**.
2. **Actions > demo > Run workflow**. The address is shown in the run (`https://<owner>.github.io/<repository>/`).

To see it locally on a fresh stack: `node scripts/build-demo.mjs`, then serve `_site/` with any static server. The recorder and the player are [`scripts/build-demo.mjs`](../scripts/build-demo.mjs) and [`demo/demo.js`](../demo/demo.js). The rest of this page is about hosting the real API instead.

## What runs in the cloud

For a public demo you only need the **dashboard + MES API** and a PostgreSQL database:

| Piece | Hosted demo | Local (`docker compose up`) |
|---|---|---|
| MES API + dashboard | yes, one container | yes |
| PostgreSQL | managed database | container |
| Simulator | not needed: `Mes__Demo__SeedOnStart=true` loads the same seeded history on first start | container (MQTT replay) |
| MQTT broker, Jaeger | not needed | containers |
| MCP server | optional, keep it private (see below) | container |

The data is generated with seed 42 and the plant clock is fixed, so the hosted demo shows exactly what the README shows.

## 1. Publish the images

Run the **`images`** workflow from the Actions tab (manual only). It pushes:

```
ghcr.io/<owner>/mes-mcp-api:<tag>
ghcr.io/<owner>/mes-mcp-mcp:<tag>
ghcr.io/<owner>/mes-mcp-simulator:<tag>
```

GitHub creates new packages as **private**. Either make `mes-mcp-api` public in the package settings, or give the
cloud a registry credential (a token with `read:packages`).

## 2. Azure Container Apps (example)

```bash
RG=mes-mcp-demo; LOC=brazilsouth; ENV=mes-mcp-env
PG=mes-mcp-pg-$RANDOM            # must be globally unique
PGPASS='<generate a strong password>'

az group create -n $RG -l $LOC
az containerapp env create -n $ENV -g $RG -l $LOC

# Smallest burstable PostgreSQL; allow access from Azure services only.
az postgres flexible-server create -g $RG -n $PG -l $LOC --tier Burstable --sku-name Standard_B1ms \
  --version 17 --admin-user mesadmin --admin-password "$PGPASS" --public-access 0.0.0.0
az postgres flexible-server db create -g $RG -s $PG -d mes

az containerapp create -n mes-api -g $RG --environment $ENV \
  --image ghcr.io/<owner>/mes-mcp-api:latest --target-port 8080 --ingress external \
  --min-replicas 1 --max-replicas 1 \
  --secrets "db=Host=$PG.postgres.database.azure.com;Database=mes;Username=mesadmin;Password=$PGPASS;SSL Mode=Require" \
            "mcp-key=<random>" "approver-key=<random>" "ingest-key=<random>" \
  --env-vars ConnectionStrings__Mes=secretref:db Mes__Keys__Mcp=secretref:mcp-key \
             Mes__Keys__Approver=secretref:approver-key Mes__Keys__Ingest=secretref:ingest-key \
             Mes__Demo__SeedOnStart=true

# Show the public URL, then set it so approval links point to it.
FQDN=$(az containerapp show -n mes-api -g $RG --query properties.configuration.ingress.fqdn -o tsv)
az containerapp update -n mes-api -g $RG --set-env-vars Mes__Changes__PublicUrl=https://$FQDN
```

Remove everything with `az group delete -n $RG`.

Any container host works the same way (Fly.io, Render, a VM with Docker): one container from `mes-mcp-api`, the
environment variables above, and a PostgreSQL connection string.

## Settings

| Variable | Purpose |
|---|---|
| `ConnectionStrings__Mes` | PostgreSQL connection string (secret) |
| `Mes__Keys__Mcp`, `Mes__Keys__Approver`, `Mes__Keys__Ingest` | Role keys (secrets). Use long random values, never the local defaults |
| `Mes__Demo__SeedOnStart` | `true`: load the seeded history when the database is empty |
| `Mes__Demo__Seed` | Seed for that history (default 42) |
| `Mes__Changes__PublicUrl` | Base URL shown in approval messages |
| `Mes__Mqtt__Host`, `Mes__Mqtt__Port`, `Mes__Mqtt__TopicRoot` | Shop-floor adapter (off when `Host` is empty) |
| `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_SERVICE_NAME` | Send traces to an OTLP endpoint (off when empty) |

## Safety notes for a public URL

- Reads are open on purpose (fictional data). Every write still needs the approver key, which only people hold.
- **Do not expose the MCP endpoint publicly as is.** It has no user authentication: anyone could make the AI-side
  proposals. Keep it on internal ingress, run it locally against the hosted API, or put an authenticating proxy
  in front of it.
- Do not open PostgreSQL, MQTT or Jaeger to the internet.
