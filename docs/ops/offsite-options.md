# Off-site copy: where, how the bucket is set up, what it costs (O2)

The `offsite` service (`docker-compose.prod.yml`, script `ops/offsite/offsite.sh`) uploads every new complete local backup to an S3 bucket with [restic](https://restic.net). restic **encrypts on the server before upload**, so the provider never sees the data. The restic password (`OFFSITE_RESTIC_PASSWORD`) is kept like the PAN keys: in `.env` and in the owner's password manager, never next to the backups. **Lose it and the off-site copy is unreadable for good.**

Restoring from it: [offsite-restore.md](offsite-restore.md). The local backups: [backup-restore.md](backup-restore.md).

**Before any command on this page**, in the checkout's folder (again in every new shell):
```sh
export COMPOSE_FILE=docker-compose.prod.yml
```
A checkout has two compose files: `docker-compose.yml` is the developer's stack. Without this line every `docker compose` command below would act on the wrong one.

## 1. Where: AWS S3 Mumbai (ap-south-1) by default
- **Why India:** the Companies (Accounts) Rules 2014, rule 3(5), require a company that keeps its books electronically to keep a daily backup on servers physically located in India. This applies to **companies** (Pvt Ltd, Ltd, OPC) only. A proprietorship or partnership is not bound by it, but India is still the simple choice.
- **Why AWS S3:** a Mumbai region, S3 Object Lock in COMPLIANCE mode, fine-grained IAM (a key that can write but never delete old versions), budget alarms. restic speaks S3 natively.
- **Any other S3-compatible target works** (set `OFFSITE_REPOSITORY`), as long as it offers versioning, Object Lock and a key that can't delete versions. Without those, someone with root on the server can wipe the off-site copy too.

### Prices (providers' own pages, December 2026, excluding 18% GST)
| | AWS S3 Standard, ap-south-1 (default) | Akamai/Linode Object Storage | DigitalOcean Spaces | Wasabi |
|---|---|---|---|---|
| Storage | $0.025/GB-month (first 50 TB), then $0.024, $0.023 | $0.02/GB; minimum $5/month for 250 GB | $5/month for 250 GiB + 1 TiB transfer | $7.99/TB-month, 1 TB and 90-day minimum |
| Requests | PUT/COPY/POST/LIST $0.005 per 1,000; GET $0.004 per 10,000 | included | included | included |
| Download (a restore) | $0.1093/GB (first 10 TB, after the global free tier), then $0.085, $0.082, $0.080 | included within the transfer pool | 1 TiB included | free within limits |
| India region | Mumbai | Chennai, Mumbai | Bangalore | **none** |
| Object Lock | yes (COMPLIANCE + GOVERNANCE) | yes; versioning on E2/E3 endpoints only | **not documented** | yes |
| Fits rule 3(5) | yes | yes | yes, if Object Lock is confirmed | no |

Google Cloud Storage (Mumbai) also fits; its price was not confirmed from Google's page, so it is left out of the table.

Sources: [AWS S3 pricing](https://aws.amazon.com/s3/pricing/) (figures from the AWS price-list API, `AmazonS3`, region `ap-south-1`), [Akamai/Linode Object Storage pricing](https://www.linode.com/pricing/#object-storage), [DigitalOcean Spaces pricing](https://www.digitalocean.com/pricing/spaces-object-storage), [Wasabi pricing](https://wasabi.com/pricing). Check them before buying: prices change.

### What a shop pays (estimate)
D = the size of one local backup set (today ≈ 0.26 MB on demo data; a busy shop may reach 100 MB to 1 GB after some years).
- **Live repository:** up to 34·D. Retention keeps 14 daily + 12 monthly + 8 yearly snapshots. `pg_dump -Fc` files are compressed, so restic dedups little between days: assume the worst case, every snapshot unique.
- **Hidden old versions:** forget/prune make data noncurrent every day (about one D per day). The lifecycle rule deletes noncurrent versions after **90 days**, so up to ≈ 90·D more. With 30 days it would be ≈ 30·D.
- **Requests and the monthly check** (reads 1/12 of the repository back): cents per month.

| D | 90-day lifecycle (chosen) | 30-day lifecycle |
|---|---|---|
| 100 MB | ≈ 12.4 GB ≈ **$0.31/month** | ≈ 6.4 GB ≈ $0.16/month |
| 1 GB | ≈ 124 GB ≈ **$3.10/month** | ≈ 64 GB ≈ $1.60/month |

A full restore downloads one snapshot (D), e.g. 1 GB ≈ $0.11.

The 90 days cost about twice as much as 30 days. They buy two more months in which hidden data can be recovered, for example when an attack is noticed late (section 3).

## 2. The bucket: exact settings (AWS console or CLI, done once by the owner's admin login, never by the server)
1. **Create** the bucket in `ap-south-1` with **Object Lock enabled at creation**. It can also be enabled later on a versioned bucket, but objects already there stay unlocked. Versioning is switched on with it and can't be suspended afterwards.
2. **Default retention:** Object Lock → default retention **COMPLIANCE, 30 days**. COMPLIANCE means nobody, not even the AWS root user, can delete or overwrite a locked version or shorten its lock before the 30 days are over. Side effect: anything uploaded by mistake is paid for 30 days, and the bucket can't be deleted while it holds locked versions.
3. **Block Public Access:** all four settings on.
4. **Object Ownership:** Bucket owner enforced (ACLs disabled).
5. **Default encryption:** SSE-S3. This is in addition to restic's own encryption.
6. **Bucket policy:** refuse plain HTTP.
   ```json
   {
     "Version": "2012-10-17",
     "Statement": [{
       "Sid": "DenyInsecureTransport",
       "Effect": "Deny",
       "Principal": "*",
       "Action": "s3:*",
       "Resource": ["arn:aws:s3:::BUCKET", "arn:aws:s3:::BUCKET/*"],
       "Condition": { "Bool": { "aws:SecureTransport": "false" } }
     }]
   }
   ```
7. **Lifecycle rule** (whole bucket):
   - NoncurrentVersionExpiration: **90 days**;
   - Expired object delete markers: delete (ExpiredObjectDeleteMarker);
   - AbortIncompleteMultipartUpload: **7 days** (a network cut during an upload leaves parts behind).
   ```json
   {
     "Rules": [{
       "ID": "caratflow-offsite",
       "Status": "Enabled",
       "Filter": {},
       "NoncurrentVersionExpiration": { "NoncurrentDays": 90 },
       "Expiration": { "ExpiredObjectDeleteMarker": true },
       "AbortIncompleteMultipartUpload": { "DaysAfterInitiation": 7 }
     }]
   }
   ```
8. **Budget alarm:** AWS has no storage quota. Set an AWS Budget (e.g. $10/month) that mails the owner, so a runaway upload, or someone using the key to store junk, is noticed.

### Three IAM identities
- **Server key** (an IAM user whose access key goes into `.env` as `OFFSITE_ACCESS_KEY_ID` / `OFFSITE_SECRET_ACCESS_KEY`). The smallest policy restic needs, plus an explicit Deny of everything that could destroy data or loosen the bucket:
  ```json
  {
    "Version": "2012-10-17",
    "Statement": [
      { "Sid": "List", "Effect": "Allow",
        "Action": ["s3:ListBucket", "s3:GetBucketLocation"],
        "Resource": "arn:aws:s3:::BUCKET" },
      { "Sid": "ReadWrite", "Effect": "Allow",
        "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"],
        "Resource": "arn:aws:s3:::BUCKET/*" },
      { "Sid": "NeverDestroy", "Effect": "Deny",
        "Action": [
          "s3:DeleteObjectVersion", "s3:PutObjectRetention", "s3:PutObjectLegalHold",
          "s3:BypassGovernanceRetention", "s3:PutBucket*", "s3:DeleteBucket*",
          "s3:PutLifecycleConfiguration", "s3:PutBucketObjectLockConfiguration"
        ],
        "Resource": ["arn:aws:s3:::BUCKET", "arn:aws:s3:::BUCKET/*"] }
    ]
  }
  ```
  `s3:DeleteObject` without a version id only adds a **delete marker** in a versioned bucket. restic needs it for its lock files and for forget/prune. The explicit Deny wins over any Allow, also one added later by mistake.
- **Read-only key** (for the 3-monthly check from another PC, [offsite-restore.md](offsite-restore.md) section 4): `s3:ListBucket` + `s3:GetBucketLocation` on the bucket, `s3:GetObject` on `BUCKET/*`, nothing else. Use it with `restic --no-lock`, because restic can't write a lock file with it.
- **Admin** (an IAM user or role with MFA, **never on the server**): the bucket settings above, and recovery after an attack (removing delete markers). Its password and MFA device stay with the owner.

## 3. How restic behaves on this bucket
- **Lock files:** restic writes a small lock object for each run and deletes it at the end. With versioning, that "delete" is only a delete marker. The lifecycle rule cleans these up.
- **Stale locks:** every restic run writes a lock file and removes it at the end. A run killed halfway (kill -9, out of memory, a container or server that dies) leaves its lock behind, and **restic does not skip it by itself**:
  - a leftover lock of an upload blocks forget, prune and check (they need the repository to themselves);
  - a leftover lock of a check or prune blocks everything, uploads included (restic exit 11, "unable to create lock").

  So the service runs `restic unlock` before every upload, check, prune and restore. It removes only **stale** locks, never one of a run that is busy now (no `--remove-all`):
  - a lock made in the same container whose process is gone goes at once;
  - a lock made anywhere else (the service before a restart, a `docker compose run`) goes only once it is **30 minutes** old. restic refreshes a live lock every 5 minutes.

  Until then the log says "repository is LOCKED (exit 11)" and the service tries again every 5 minutes. That is not damage: a check that could not run is not counted as failed, but the off-site ping stays off until a check has really run. Recovery needs nobody. Only if you are sure that no restic run is busy (the `offsite` service stopped, no `docker compose run` open) may you remove all locks at once: `docker compose run --rm --no-deps offsite restic unlock --remove-all`.
- **forget and prune:** the service runs `forget` (keep `OFFSITE_KEEP_DAILY` / `MONTHLY` / `YEARLY`) after each upload and `prune` weekly. Their deletes are delete markers too: the data becomes **noncurrent** and stays, readable by the admin, until the lifecycle rule removes it **90 days** later. A version is also locked for **30 days** from its upload, so the 90 days always come later.
- **How long old data stays:** at least 30 days after upload (lock); after a snapshot is forgotten and pruned, its unique data stays 90 more days as noncurrent versions. The cost is in section 1.
- **What a thief with root on the server can do with the server key:**
  - **hide** data: delete everything, which only adds delete markers;
  - **overwrite** a key with garbage: this creates a new version, and the old one stays;
  - upload junk (the budget alarm notices it).
  
  They can **not** delete a version, shorten a lock, change the lock, suspend versioning, change the lifecycle or delete the bucket. The drill checked all of this on SeaweedFS with the same permissions. AWS IAM itself was not tested.
- **Recovery after such an attack** (admin key, from another PC):
  - remove the delete markers (`aws s3api list-object-versions ... DeleteMarkers` → `delete-object --version-id <marker id>`);
  - for an overwritten key, copy the previous version back;
  - then run `restic check`. [offsite-restore.md](offsite-restore.md) section 3 has the commands.
  
  This must happen within 90 days of the attack, which is why the 3-monthly check exists.

## 4. Open question for the client's CA: how long to keep yearly snapshots
`OFFSITE_KEEP_YEARLY=8` keeps one snapshot per year for 8 years. Two laws pull in opposite directions:
- The Companies Act 2013, s.128(5), wants books of account kept for **8 years**.
- The DPDP Act 2023 wants personal data (customers' names, phones, addresses, PANs) kept **no longer than needed** for its purpose.

Ask the client's CA how many years apply to this client (company or not, GST and income-tax periods), and whether old customer data must be removed or masked in the yearly copies. Until then 8 stays.
