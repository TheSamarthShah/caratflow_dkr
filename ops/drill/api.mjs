// O2 drill: talks to a drill API over HTTP, like the UI does. Node 18+ (global fetch). Never for a real shop.
//   node api.mjs seed   <tagA> <tagB>   a customer with a PAN, bill A posted, bill B posted and VOIDED; ids on stdout (JSON)
//   node api.mjs verify <ids.json>      sign in; bill A is POSTED, bill B is VOID with its refund, the customer's PAN last 4
// Settings from the environment (the drill passes them; nothing here is a real secret):
//   DRILL_API (http://127.0.0.1:18080), DRILL_CLIENT, DRILL_LOGIN, DRILL_PASSWORD
import { readFileSync } from 'node:fs';

const api = process.env.DRILL_API;
const [cmd, ...args] = process.argv.slice(2);

async function call(method, path, body, token) {
  const res = await fetch(api + path, {
    method,
    headers: { 'content-type': 'application/json', ...(token ? { authorization: `Bearer ${token}` } : {}) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await res.text();
  let json;
  try { json = JSON.parse(text); } catch { json = { raw: text }; }
  if (!res.ok) throw new Error(`${method} ${path} -> ${res.status}: ${JSON.stringify(json.messages ?? json).slice(0, 600)}`);
  return json.data;
}

async function signIn() {
  const data = await call('POST', '/api/auth/login', {
    clientCode: process.env.DRILL_CLIENT, loginName: process.env.DRILL_LOGIN, password: process.env.DRILL_PASSWORD,
  });
  return data.accessToken;
}

const B = '/api/sales/invoices';

/** One bill of one tag, paid by card (cash over 2 lakh is refused, s.269ST), posted. */
async function postBill(token, tagId, partyId) {
  const body = { partyId, custName: 'Drill Customer', custAddress: '5 Drill Road, Ahmedabad', custPhone: '9000000099', lines: [{ tagId, tagRowVersion: 1 }] };
  const net = (await call('POST', `${B}/calculate`, body, token)).bill.totals.netPayable;
  const draft = (await call('POST', `${B}/save`, { ...body, payments: [{ mode: 'CARD', amount: net }] }, token)).bill;
  const posted = await call('POST', `${B}/${draft.id}/post`, { rowVersion: draft.rowVersion }, token);
  const bill = posted.bill ?? posted;
  return { id: bill.id, rowVersion: bill.rowVersion, invoiceNo: bill.invoiceNo, net };
}

if (cmd === 'seed') {
  const [tagA, tagB] = args.map(Number);
  const token = await signIn();
  const code = `DRILL${Date.now() % 100000}`;
  const saved = await call('POST', '/api/parties/save', {
    add: [{ partyCode: code, name: 'Drill Customer', isCustomer: true, isSupplier: false, isLabour: false,
      isHallmarkCenter: false, isActive: true, stateCode: '24', phone: '9000000099', address: '5 Drill Road', city: 'Ahmedabad', pan: 'ABCDE1234F', panChanged: true }],
    update: [], delete: [],
  }, token);
  const partyId = saved.insertedKeys[0];
  const a = await postBill(token, tagA, partyId);
  const b = await postBill(token, tagB, partyId);
  const voided = await call('POST', `${B}/${b.id}/void`, {
    rowVersion: b.rowVersion, reason: 'Drill: wrong piece', refunds: [{ mode: 'CARD', amount: b.net }], oldGoldReturned: false,
  }, token);
  console.log(JSON.stringify({ partyId, pan: 'ABCDE1234F', posted: a, voided: { ...b, status: voided.bill.status } }));
} else if (cmd === 'verify') {
  const ids = JSON.parse(readFileSync(args[0], 'utf8'));
  const token = await signIn();
  const a = await call('GET', `${B}/${ids.posted.id}`, undefined, token);
  const b = await call('GET', `${B}/${ids.voided.id}`, undefined, token);
  const party = await call('GET', `/api/parties/${ids.partyId}`, undefined, token);
  const ok = a.status === 'POSTED' && a.invoiceNo === ids.posted.invoiceNo
    && b.status === 'VOID' && b.invoiceNo === ids.voided.invoiceNo && b.void?.reason === 'Drill: wrong piece'
    && party.panLast4 === ids.pan.slice(-4);
  console.log(JSON.stringify({
    signIn: 'ok', posted: [a.invoiceNo, a.status], voided: [b.invoiceNo, b.status, b.void?.reason],
    panLast4: party.panLast4, ok,
  }));
  process.exit(ok ? 0 : 1);
} else {
  console.error('usage: node api.mjs seed <tagA> <tagB> | verify <ids.json>');
  process.exit(2);
}
