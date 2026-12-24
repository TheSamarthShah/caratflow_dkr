import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

/** Set by run.sh. The owner password is a throwaway made per run; it never leaves the run's temp folder. */
export const env = {
  baseUrl: required('E2E_BASE_URL'),
  ownerLogin: required('E2E_OWNER_LOGIN'),
  ownerPassword: required('E2E_OWNER_PASSWORD'),
  /** The run's temp folder outside the repo: the staff passwords made in global setup are kept there. */
  work: required('E2E_WORK'),
};

function required(name: string): string {
  const v = process.env[name];
  if (!v) throw new Error(`${name} is not set: run the tests through ops/e2e/run.sh`);
  return v;
}

export interface Staff { login: string; password: string; fullName: string; role: string }
export interface StaffFile { cashier1: Staff; cashier2: Staff; manager: Staff }

const staffFile = () => join(env.work, 'staff.json');
export const saveStaff = (s: StaffFile) => writeFileSync(staffFile(), JSON.stringify(s), { mode: 0o600 });
export const staff = (): StaffFile => JSON.parse(readFileSync(staffFile(), 'utf8')) as StaffFile;
