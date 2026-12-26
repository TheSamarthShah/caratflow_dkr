import { APIRequestContext, request } from '@playwright/test';
import { env } from './env';

/**
 * The app's own API, used for setting up made-up data and for reading what a test can't see on one screen (never SQL).
 * Every call carries the signed-in user's access token, exactly like the app.
 */
export class Api {
  private constructor(private readonly ctx: APIRequestContext, private token: string, readonly login: string) {}

  static async signIn(login: string, password: string): Promise<Api> {
    const ctx = await request.newContext({ baseURL: env.baseUrl, ignoreHTTPSErrors: true });
    const res = await ctx.post('/api/auth/login', { data: { loginName: login, password } });
    if (res.status() === 429) throw new Error(`sign-in of ${login}: 429, the request limit of NGINX`); // an HTML page, not JSON
    const body = await res.json();
    if (!res.ok()) throw new Error(`sign-in of ${login} failed (${res.status()}): ${JSON.stringify(body.messages ?? body)}`);
    return new Api(ctx, body.data.accessToken, login);
  }

  static owner(): Promise<Api> {
    return Api.signIn(env.ownerLogin, env.ownerPassword);
  }

  /** A login with a temporary password: sign in once with it and set the real one (D14 forced change). */
  static async setFirstPassword(login: string, temporary: string, password: string): Promise<void> {
    const ctx = await request.newContext({ baseURL: env.baseUrl, ignoreHTTPSErrors: true });
    const first = await ctx.post('/api/auth/login', { data: { loginName: login, password: temporary } });
    const firstBody = await first.json();
    if (first.status() !== 403 || firstBody.messages?.[0]?.code !== 'PASSWORD_CHANGE_REQUIRED') {
      throw new Error(`expected PASSWORD_CHANGE_REQUIRED for ${login}, got ${first.status()} ${JSON.stringify(firstBody.messages)}`);
    }
    const res = await ctx.post('/api/auth/password/expired', { data: { loginName: login, password: temporary, newPassword: password } });
    if (!res.ok()) throw new Error(`password change of ${login} failed (${res.status()}): ${await res.text()}`);
    await ctx.dispose();
  }

  async raw(method: 'GET' | 'POST', path: string, data?: unknown) {
    const res = method === 'GET'
      ? await this.ctx.get(`/api/${path}`, { headers: this.auth() })
      : await this.ctx.post(`/api/${path}`, { headers: this.auth(), data: data ?? {} });
    const text = await res.text();
    let body: any = null;
    try { body = JSON.parse(text); } catch { body = text; }
    return { status: res.status(), body };
  }

  async get<T = any>(path: string): Promise<T> {
    const r = await this.raw('GET', path);
    if (r.status >= 300) throw new Error(`GET ${path} → ${r.status}: ${JSON.stringify(r.body?.messages ?? r.body)}`);
    return r.body.data as T;
  }

  async post<T = any>(path: string, data?: unknown): Promise<T> {
    const r = await this.raw('POST', path, data);
    if (r.status >= 300) throw new Error(`POST ${path} → ${r.status}: ${JSON.stringify(r.body?.messages ?? r.body)}`);
    return r.body.data as T;
  }

  private auth() {
    return { Authorization: `Bearer ${this.token}` };
  }

  async dispose() {
    await this.ctx.dispose();
  }

  // ---------------------------------------------------------------- lookups

  async lookupOne(id: string, code: string, params: Record<string, unknown> = {}): Promise<Record<string, any>> {
    const res = await this.post<{ rows: Record<string, any>[] }>(`lookup/${id}`, { text: code, exact: true, params, page: { index: 0, size: 5 } });
    if (res.rows.length !== 1) throw new Error(`lookup ${id} "${code}" found ${res.rows.length} rows`);
    return res.rows[0];
  }

  // ---------------------------------------------------------------- set-up of made-up data

  /** Adds a staff user and gives it a known password (through the forced first change). */
  async addStaff(login: string, fullName: string, role: string, password: string): Promise<void> {
    const branches = await this.post<any[]>('branches/list', { page: { index: 0, size: 10 } });
    const main = branches.find((b) => b.code === 'MAIN');
    const saved = await this.post<{ temporaryPassword: string | null }>('users/save', {
      add: [{ id: login, fullName, role, branchId: main.id, isActive: true }], update: [], delete: [],
    });
    if (!saved.temporaryPassword) throw new Error(`no temporary password for ${login}`);
    await Api.setFirstPassword(login, saved.temporaryPassword, password);
  }

  /** The MAIN branch's shop details, only where missing (the keyboard test types them on the screen itself). */
  async ensureShopDetails(): Promise<void> {
    const branches = await this.post<any[]>('branches/list', { page: { index: 0, size: 10 } });
    const main = await this.get<any>(`branches/${branches.find((b) => b.code === 'MAIN').id}`);
    if (main.legalName && main.gstin && main.address && main.invoicePrefix) return;
    await this.post('branches/save', {
      add: [], delete: [],
      update: [{
        ...main, legalName: 'E2E Test Jewellers Pvt Ltd', gstin: '24ABCDE1234F1Z5', address: '12 Made-up Bazaar Road',
        city: 'Testnagar', pincode: '380001', phone: '9876500001',
      }],
    });
  }

  /** A new daily rate, effective now (rates are add-only: the newest one counts). */
  async addRate(purityCode: string, sell: string, buy: string): Promise<void> {
    const purity = await this.lookupOne('purity', purityCode);
    await this.post('rates/save', { add: [{ purityId: purity.id, sellRatePerGram: sell, buyRatePerGram: buy, allBranches: false }], update: [], delete: [] });
  }

  /** A plain piece without stones: category, purity, gross weight (text, 3 decimals), making per gram. */
  async addTag(p: { category: string; purity: string; gross: string; makingPerGram: string; cost?: string }): Promise<Tag> {
    const category = await this.lookupOne('inventory.category', p.category);
    const purity = await this.lookupOne('purity', p.purity, { metalType: category.metalType });
    const saved = await this.post<{ tag: any }>('stock/tags/save', {
      header: {
        id: null, rowVersion: null, categoryId: category.id, purityId: purity.id, grossWt: p.gross,
        makingType: 'PER_GRAM', makingValue: p.makingPerGram, costAmount: p.cost ?? '1000.00',
        receivedOn: new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date()), remarks: 'made-up e2e piece',
      },
      stones: { add: [], update: [], delete: [] },
      huids: { add: [], update: [], delete: [] },
    });
    return { id: saved.tag.id, tagNo: saved.tag.tagNo, gross: p.gross, makingPerGram: p.makingPerGram };
  }

  /** A gold category of the spec's own, so a stock count of it holds only the spec's pieces. Returns its code. */
  async addCategory(name: string): Promise<string> {
    const letters = () => Array.from({ length: 6 }, () => String.fromCharCode(65 + Math.floor(Math.random() * 26))).join('');
    const code = `E2E${letters()}`;
    await this.post('inventory/categories/save', {
      add: [{ code, name, metalType: 'GOLD', tagPrefix: letters(), defaultMakingType: 'PER_GRAM', defaultMakingValue: '450', isActive: true }],
      update: [], delete: [],
    });
    return code;
  }

  /** Cancels the branch's open stock count, if any (one left by a failed run would stop the next one starting). */
  async cancelOpenCount(reason: string): Promise<void> {
    const counts = await this.post<{ id: number; status: string }[]>('stock/counts/list', { page: { index: 0, size: 20 } });
    for (const c of counts ?? []) if (c.status === 'OPEN') await this.post(`stock/counts/${c.id}/cancel`, { reason });
  }

  async tag(id: number): Promise<any> {
    return this.get(`stock/tags/${id}`);
  }

  /** Today's bills list answer (rows and the drawer sums) of the signed-in branch. */
  async todaysBills(): Promise<any> {
    return this.post('sales/invoices/list', { page: { index: 0, size: 200 } });
  }

  async resetPassword(login: string): Promise<string> {
    const r = await this.post<{ temporaryPassword: string }>(`users/${login}/reset-password`);
    return r.temporaryPassword;
  }
}

export interface Tag { id: number; tagNo: string; gross: string; makingPerGram: string }
