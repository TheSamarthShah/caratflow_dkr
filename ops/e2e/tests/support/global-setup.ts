import { randomBytes } from 'node:crypto';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import { Api } from './api';
import { env, saveStaff, StaffFile } from './env';

/**
 * Made-up staff for the run, added by the owner through the Users API (D14: a temporary password, then the forced
 * change on first sign-in). Their passwords are random and kept only in the run's temp folder. A second `run.sh test`
 * on the same stack reuses them.
 */
export default async function globalSetup() {
  if (existsSync(join(env.work, 'staff.json'))) return;
  const owner = await Api.owner();
  const pw = () => `E2e-${randomBytes(12).toString('hex')}`;
  const s: StaffFile = {
    cashier1: { login: 'e2e.cashier1', fullName: 'Counter One (test)', role: 'CASHIER', password: pw() },
    cashier2: { login: 'e2e.cashier2', fullName: 'Counter Two (test)', role: 'CASHIER', password: pw() },
    manager: { login: 'e2e.manager', fullName: 'Floor Manager (test)', role: 'MANAGER', password: pw() },
  };
  for (const u of Object.values(s)) await owner.addStaff(u.login, u.fullName, u.role, u.password);
  saveStaff(s);
  await owner.dispose();
}
