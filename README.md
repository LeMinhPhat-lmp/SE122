# AERS

AERS is a .NET 10 agent registry and task relay.

## Quick start

```bash
mise exec -- dotnet build SE122.slnx
mise exec -- dotnet test SE122.slnx
cp deploy/.env.example deploy/.env
# Set AERS_REGISTRATION_KEY and POSTGRES_PASSWORD in deploy/.env.
docker compose -f deploy/docker-compose.yml up --build
```

See [docs/](docs/) for implementation notes, design documents, and test evidence.