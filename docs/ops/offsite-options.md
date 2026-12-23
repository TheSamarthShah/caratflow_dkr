# Off-site copy: options to choose from (O1, nothing set up yet)

The off-site copy is **encrypted on the server before upload**, for example with `restic`, whose repositories are encrypted and deduplicated. A backup holds every customer's name, phone, address and bills, and the provider must never be able to read it. The restic password is kept like the PAN keys: in `.env` and in the owner's password manager, never next to the backups.

Size today: about 0.26 MB per backup (demo data). A busy shop may reach a few GB in some years. With restic dedup, 14 + 12 backups cost little more than one.

Prices as found on 23 Dec 2026 (from price summaries, not the providers' own pages; check them before buying). VAT/GST not included.

| | Backblaze B2 | Hetzner Storage Box BX11 | Cloudflare R2 |
|---|---|---|---|
| Type | S3-compatible object storage | 1 TB box (SFTP, SMB, restic over SFTP) | S3-compatible object storage |
| Price | about $6.95 / TB / month, by use; first 10 GB free (sources differ) | €3.20 / month, flat, for 1 TB | $0.015 / GB / month (≈ $15 / TB); first 10 GB / month free; a rise to $0.0185 is reported for 2027 |
| Download (a restore) | free up to 3× the stored amount per month, then $0.01 / GB | included | free |
| A few GB costs | ≈ $0 (free 10 GB) | €3.20 | ≈ $0 (free 10 GB) |
| Where | US or EU regions | Germany or Finland | "auto"; Asia-Pacific location hint |
| Delete protection | Object Lock (a ransomware-proof copy: even a stolen key can't delete it for N days) | snapshots of the box (made by Hetzner, not deletable from the server's SFTP login) | bucket lock rules |
| Fits us because | cheapest at small sizes, Object Lock, restic speaks S3 | flat price, simplest (no API keys, an SFTP login), very cheap per TB | free egress, a location near India |

**My suggestion:** Backblaze B2 with Object Lock (30 days) plus restic.
- At our sizes it is free or near free.
- Object Lock also covers the worst case: someone who gets root on the server can't wipe the off-site copy along with it.
- Hetzner is the simplest if the client's server is already at Hetzner.

**For you to decide:**
1. Which provider.
2. Whether customer data may be stored outside India for this client. Under the DPDP Act 2023 a transfer is allowed unless the government restricts the country. Check with the client or its CA.
3. Who holds the restic password and the PAN keys.

Sources:
- [Backblaze B2 pricing 2026 (egresscost.com)](https://egresscost.com/backblaze-b2/)
- [Backblaze B2 pricing and free tier (nubbo.app)](https://nubbo.app/articles/backblaze-b2-pricing-and-free-tier/)
- [Backblaze vs Wasabi, R2, S3 2026 (shattered.io)](https://shattered.io/backblaze-pricing-b2-vs-wasabi-r2-s3-gcs-2026/)
- [Hetzner Storage Box BX11 (cloudtier.io)](https://cloudtier.io/storage/hetzner/hetzner-storage-box-bx11/)
- [Hetzner Storage Box (serverspotter.com)](https://serverspotter.com/blog/what-is-hetzner-storage)
- [Cloudflare R2 pricing (developers.cloudflare.com)](https://developers.cloudflare.com/r2/pricing/index.md)
- [Cloudflare R2 pricing 2026 (egresscost.com)](https://egresscost.com/cloudflare/)
- [Cloudflare R2 free tier (nubbo.app)](https://nubbo.app/articles/cloudflare-r2-free-tier/)
