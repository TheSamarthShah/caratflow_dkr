# Restore from the off-site copy alone (O2)

For the day the shop's server is gone: dead disk, theft, ransomware. You start with **a new, empty server**, **a copy of the shop's `.env`** (from the owner's password manager) and **the off-site bucket**. Nothing else from the old server is needed.

Bucket settings, keys and costs: [offsite-options.md](offsite-options.md). Restoring a local backup on a working server: [backup-restore.md](backup-restore.md).

**Before any command on this page**, in the checkout's folder (again in every new shell):
```sh
export COMPOSE_FILE=docker-compose.prod.yml
```
A checkout has two compose files: `docker-compose.yml` is the developer's stack. Without this line every `docker compose` command below would act on the wrong one.

## 0. What you need
- A Linux server with Docker (Engine 25+, Compose v2.23+) and git, with internet access to the bucket and the image registry.
- The shop's **original `.env`**. It holds `OFFSITE_RESTIC_PASSWORD`, which opens the off-site copy, and the `PAN_*` keys plus `CLIENT_CODE`, without which every restored PAN stays unreadable. `POSTGRES_USER` must stay the same, because the restored databases belong to that owner.
- A login to the image registry (`DOCKERHUB_USER`) if the images are private.
- If the server key in `.env` may be stolen (the old server was broken into): first make a **new server key** with the same policy, put it into `.env`, and disable the old one in IAM. Removing delete markers after an attack: section 3.

## 1. A fresh checkout and the .env
```sh
git clone <the CaratFlow repository> caratflow && cd caratflow
git checkout <the release tag the shop ran>
export COMPOSE_FILE=docker-compose.prod.yml   # NOT the developer's docker-compose.yml; again in every new shell
cp /path/to/the/shop/.env .env && chmod 600 .env
docker login                     # only if the images are private
docker compose pull
```

## 2. Restore
1. **Fetch the newest snapshot** into `./backups` (the `BACKUP_DIR` of `.env`; adjust the path if it is different):
   ```sh
   docker compose run --rm --no-deps -v ./backups:/restore offsite restore
   ```
   - This restores the latest snapshot into `backups/daily/<stamp>/`. restic checks every file (`--verify`), then the script compares the backup's own `SHA256SUMS`. The last line says `restored daily/<stamp> (checksums match)`.
   - To pick an older snapshot: `... offsite restic snapshots`, then `... offsite restore <snapshot id>`.
   - Wrong `OFFSITE_RESTIC_PASSWORD`: "WRONG restic password", nothing is written.
2. **Start only the database:**
   ```sh
   docker compose up -d --wait db
   ```
3. **Restore the databases with the owner login.** The owner password goes in through stdin for this one run, so it never appears in `ps` or `docker inspect`:
   ```sh
   grep '^POSTGRES_PASSWORD=' .env | cut -d= -f2- | docker compose run --rm -T --no-deps \
     -e PGUSER=<POSTGRES_USER from .env> --entrypoint /bin/sh backup /ops/restore.sh --owner-password-stdin /backups/daily/<stamp>
   ```
   - It ends every restored sign-in session (reason `RESTORED`, or `EXPIRED` for a backup made before that migration): everybody signs in again.
   - It refuses to run with the backup login, `caratflow_backup`, which may only read.
4. **Start everything:**
   ```sh
   docker compose up -d --wait
   ```
   - `migrate` sets the passwords of `caratflow_app` and `caratflow_backup` again and applies newer scripts.
   - The API starts, the `backup` service makes its first local backup, and `offsite` uploads it into the same repository.
5. **Check:**
   - sign in as the owner;
   - open the newest posted bill and a VOID bill;
   - open a customer with a PAN: the full PAN must show (it needs the same `PAN_*` keys);
   - `docker compose ps`: everything healthy (`offsite` turns healthy after its first upload);
   - the outside monitor gets its pings again.
6. Tell the staff that their passwords are those of the backup's moment. Disable again any login that was disabled after it.

Drill (`ops/drill/drill.sh`), 23 Dec 2026, on throwaway containers: a local S3 server (SeaweedFS 4.59, Object Lock COMPLIANCE) and demo data, about 0.5 MB per backup:
- step 1 (restic restore + checksums): 3 s;
- steps 2 and 3 (db up + restore.sh): 11 s;
- step 4 (migrate, api, backup, offsite up): 6 s;
- from an empty folder to a signed-in shop, including the clone and a cached image build: 80 s.

The checks passed: sign-in, the posted bill MAIN/2627/000001, the VOID bill MAIN/2627/000002 with its reason, and the PAN (decrypted with the `.env` keys, lookup HMAC equal; refused with other keys). Sessions were ended with reason `RESTORED`. A real shop's restore is slower: download speed × backup size.

## 3. After an attack on the bucket: delete markers (admin key, from another PC)
If someone used the server key to "delete" the off-site copy, `restic snapshots` shows nothing (or "wrong password or no key found": the key files are hidden too), but every version is still in the bucket. With the **admin** login (never on the server), using the AWS CLI:
1. Stop the `offsite` service on the server, or make sure that server is off, so nothing writes while you repair.
2. Find when the attack began: the time of the first unexpected delete marker, e.g. `aws s3api list-object-versions --bucket $B --prefix caratflow/keys/`. The keys are never deleted by restic itself.
3. Remove **only the delete markers that are the current version and were made since then**:
   ```sh
   B=<bucket>; SINCE=2026-12-23T16:30:00   # UTC, a little before the attack
   aws s3api list-object-versions --bucket $B --prefix caratflow/ \
     --query 'DeleteMarkers[?IsLatest].[Key,VersionId,LastModified]' --output text |
   awk -v since="$SINCE" '$3 >= since { print $1, $2 }' |
   while read -r key id; do aws s3api delete-object --bucket $B --key "$key" --version-id "$id" </dev/null; done
   ```
   Don't remove all the markers. restic's own older deletes are markers too: its lock files and the packs that prune removed. Bringing those back gives "repository is already locked" errors and dead data. If that happens anyway, `restic unlock` and a `prune` clean it up.
- An object overwritten with garbage has its good content in the previous version. Find it with `aws s3api list-object-versions --bucket $B --prefix <key>` and copy it back with `aws s3api copy-object --bucket $B --key <key> --copy-source "$B/<key>?versionId=<old id>"`.
- Then check the repository: `docker compose run --rm --no-deps offsite check 1/1` reads everything back. Afterwards make a new server key and disable the old one.
- This works for 90 days after the attack (the lifecycle rule). Afterwards the noncurrent versions are gone.

## 4. Every 3 months: a check from another PC with the read-only key
This proves the copy can be read without the server, and notices hidden data (delete markers) long before the 90 days are over.
1. On any PC with Docker, with the **read-only key** (not the server key) and the restic password from the password manager:
   ```sh
   docker run --rm -it \
     -e AWS_ACCESS_KEY_ID=<read-only key id> -e AWS_SECRET_ACCESS_KEY=<read-only secret> -e AWS_DEFAULT_REGION=ap-south-1 \
     -e RESTIC_REPOSITORY=s3:https://s3.ap-south-1.amazonaws.com/<bucket>/caratflow \
     --entrypoint sh restic/restic:0.20.0
   ```
   This is the only place where the secrets are typed on a command line. They are visible in that PC's `ps` while the container runs, so use your own PC, not a shared one. Inside the container:
   ```sh
   export RESTIC_PASSWORD_FILE=/tmp/pw; read -rs P; printf '%s' "$P" > /tmp/pw; unset P   # paste the restic password
   restic snapshots --no-lock --compact
   restic restore latest --no-lock --target /tmp/r
   cd /tmp/r/backups/daily/* && sha256sum -c SHA256SUMS
   ```
2. **Expect:** the newest snapshot is from last night, and every checksum says OK.
   - Snapshots missing or too old: read `docker compose logs offsite` on the server, and look for delete markers (section 3).
3. Write the date and the result in the shop's log book.
