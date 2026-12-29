# Running and maintaining it

Run these commands from the project folder.

## Settings

Create a file named `.env` next to `compose.yaml`:

```bash
ADMIN_TOKEN=a-long-random-value
MASTER_KEY=another-long-random-value
```

Then run `docker compose up -d`.

| Setting | Purpose | If not set |
| --- | --- | --- |
| `ADMIN_TOKEN` | Signs in to the dashboard | Created in `/data/admin-token` |
| `MASTER_KEY` | Encrypts provider keys and saved requests | Created in `/data/master.key` |

`openssl rand -hex 32` makes a good value. Git ignores `.env`.

> [!IMPORTANT]
> Set `MASTER_KEY` before you add provider keys, and keep a copy. If it changes or is lost, saved provider keys cannot be read and you have to enter them again.

Everything else is set in the dashboard and takes effect without a restart. When running without Docker, `DataDir` sets the data folder and `ASPNETCORE_URLS` sets the address.

## Back up

Stop the gateway first, so the copy is complete:

```bash
docker compose stop
docker compose run --rm --no-deps -T --entrypoint tar gateway -C /data -cf - . > gateway-backup.tar
docker compose start
```

The backup holds the database, client key hashes, logs, and the created token and master key. Store it somewhere private. If you set `MASTER_KEY` in `.env`, keep a copy of that too.

## Restore

This replaces the current data:

```bash
docker compose down
docker compose run --rm --no-deps -T --entrypoint sh gateway -c 'find /data -mindepth 1 -delete && tar -C /data -xf -' < gateway-backup.tar
docker compose up -d
```

## Update

Back up, replace the project files with the new version, then run:

```bash
docker compose up -d --build
```

The database is updated on start. Your settings, routes, and keys are kept.

`docker compose down` keeps your data. `docker compose down -v` deletes all of it.

## Change the admin token

Set a new `ADMIN_TOKEN` in `.env` and run `docker compose up -d`. Provider keys and client keys are not affected.

## Use it from other devices

The port is open only to your own computer. A private network such as Tailscale or WireGuard, or an SSH tunnel, is the safest way to reach it from elsewhere:

```bash
ssh -L 8080:localhost:8080 you@your-server
```

If you put it on the internet, use a reverse proxy with HTTPS, turn off response buffering so streaming works, and set a long `ADMIN_TOKEN`. Block `/admin` from the outside if you can.

## Change the port

Edit the first number in `compose.yaml`. For example, `"127.0.0.1:9000:8080"` moves it to port 9000. Then run `docker compose up -d` and update your apps.

## Health checks

![Monitoring policy with provider checks and log retention](images/monitoring.png)

The gateway checks each provider every 120 seconds without using model quota. **Policy > Monitoring** changes that, and can also send real test requests to free models. Those count toward quota, so they are off by default.

## Logs

```bash
docker compose logs -f gateway
```

## Limits of this setup

Run only one copy of the gateway for each data folder. Quota is tracked in memory and saved every second, so a crash can lose about a second of counts.
