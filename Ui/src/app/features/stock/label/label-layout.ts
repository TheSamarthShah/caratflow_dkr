import { formatNumber } from '@cf/ui/core';
import { QR_QUIET, QR_SIZE, qrCode, qrPath } from './qr-code';

/** A printable part, in millimetres from the label's top left corner (C# LabelPart). */
export interface LabelPart { x: number; y: number; w: number; h: number }

/** The shop's label (C# TagLabelFormat). */
export interface LabelFormat {
  preset: string;
  widthMm: number;
  heightMm: number;
  gapMm: number;
  part1: LabelPart;
  part2: LabelPart;
  part2Turned: boolean;
}

/** What one label says (C# TagLabelDto). No cost, supplier, making or price: they are not in the answer. */
export interface TagLabel {
  tagId: number;
  tagNo: string;
  purityCode: string;
  grossWt: number;
  stoneWt: number;
  netWt: number;
  huids: readonly string[];
  copyNo: number;
}

export type Dpi = 203 | 300;
/** This PC's printer (localStorage). Shift: + is right and down. */
export interface PrinterSetup { dpi: Dpi; shiftXMm: number; shiftYMm: number }

/** One line of text, in printer dots. `squeeze`: the exact width to press it into, when it is too long. */
export interface LabelText { x: number; y: number; size: number; bold: boolean; text: string; squeeze: number | null }
export interface LabelBox { x: number; y: number; w: number; h: number }
export interface LabelDrawing {
  /** The label in dots: the SVG's viewBox, so 1 unit = 1 printer dot. */
  width: number;
  height: number;
  shiftX: number;
  shiftY: number;
  code: string;
  codeBox: LabelBox;
  /** Dots per module. */
  moduleDots: number;
  part1: { box: LabelBox; texts: LabelText[] };
  part2: { box: LabelBox; texts: LabelText[]; turn: string | null };
  /** Only on the test label: outlines and millimetre ruler. */
  ruler: { lines: string; numbers: LabelText[]; boxes: LabelBox[] } | null;
}

/** Printers sold as "203 dpi" have exactly 8 dots per millimetre. */
export const dotsPerMm = (dpi: Dpi): number => (dpi === 203 ? 8 : dpi / 25.4);

/** White kept free at a part's edge, and the paper's play above and below the code: the roll never sits perfectly. */
const EDGE_MM = 0.6;
const PLAY_MM = 0.5;
/** The narrowest module that prints dependably, and the largest that is any use. */
const MODULE_MIN_MM = 0.25;
const MODULE_MAX_MM = 0.5;
/** Room the text beside the code must keep. */
const TEXT_MIN_MM = 9.5;
const TAG_MM = 3.2;
const BODY_MM = 2.3;
/** Below this the small text gets hard to read: then the shop name goes, which the shop knows anyway. */
const BODY_MIN_MM = 2;
const LINE = 1.15;

/** Dots per module: the largest whole number that fits the part, never below 0.25 mm. */
export function moduleDots(part: LabelPart, dpi: Dpi): number {
  const d = dotsPerMm(dpi);
  const side = QR_SIZE + 2 * QR_QUIET;
  // The white border may touch the text and the part's edge, so only the paper's play is taken off.
  const byHeight = ((part.h - 2 * PLAY_MM) * d) / side;
  const byWidth = ((part.w - TEXT_MIN_MM - EDGE_MM) * d) / side;
  return Math.max(Math.ceil(MODULE_MIN_MM * d - 0.05), Math.min(Math.floor(byHeight), Math.floor(byWidth), Math.floor(MODULE_MAX_MM * d)));
}

/** Widths of Arial in thousandths of the font size. Enough to know whether a line fits; `squeeze` takes care of the rest. */
export function textWidth(text: string, size: number, bold: boolean): number {
  let sum = 0;
  for (const c of text) {
    if (c === ' ' || c === '.' || c === ',') sum += 278;
    else if (/[0-9]/.test(c)) sum += 556;
    else if (/[IJ]/.test(c)) sum += c === 'I' ? 278 : 500;
    else if (/[MW]/.test(c)) sum += 944;
    else if (/[A-Z&]/.test(c)) sum += 722;
    else if (/[a-z]/.test(c)) sum += c === 'm' || c === 'w' ? 889 : 556;
    else sum += 1000; // another script or a sign: assume wide
  }
  return (sum / 1000) * size * (bold ? 1.07 : 1);
}

interface Line { text: string; bold?: boolean; big?: boolean }

/** Lines from top to bottom, centred in the box as a block; a line that is too long gets smaller, then is squeezed. */
function lines(list: readonly Line[], box: LabelBox, d: number): LabelText[] {
  const left = Math.round(box.x + EDGE_MM * d);
  const room = box.x + box.w - EDGE_MM * d - left;
  const ratio = TAG_MM / BODY_MM;
  const units = list.reduce((n, l) => n + (l.big ? ratio : 1), 0);
  const body = Math.min(BODY_MM * d, (box.h - 2 * PLAY_MM * d) / (units * LINE));
  let y = box.y + (box.h - units * LINE * body) / 2;
  return list.map((l) => {
    const full = l.big ? body * ratio : body;
    const wide = textWidth(l.text, full, !!l.bold);
    const size = wide > room ? Math.max(full * 0.7, (full * room) / wide) : full;
    y += full * LINE;
    return {
      x: left, y: Math.round(y - full * 0.27), size: round2(size), bold: !!l.bold, text: l.text,
      squeeze: textWidth(l.text, size, !!l.bold) > room + 0.01 ? Math.floor(room) : null,
    };
  });
}

const round2 = (n: number) => Math.round(n * 100) / 100;

/** What stands on part 2 when there is room for everything. */
function weights(label: TagLabel, shopName: string, part: LabelPart): Line[] {
  const rows: Line[] = [
    { text: `G ${formatNumber(label.grossWt, 3)}` },
    { text: `N ${formatNumber(label.netWt, 3)}` },
    ...(label.stoneWt > 0 ? [{ text: `S ${formatNumber(label.stoneWt, 3)}` }] : []),
  ];
  const fits = (part.h - 2 * PLAY_MM) / ((rows.length + 1) * LINE) >= BODY_MIN_MM;
  return fits && shopName ? [{ text: shopName, bold: true }, ...rows] : rows;
}

/** "HUID ABC123", with "+2" when the piece has two more. */
export const huidText = (huids: readonly string[]): string => (huids.length > 1 ? `HUID ${huids[0]} +${huids.length - 1}` : `HUID ${huids[0]}`);

/** Everything on one label, in printer dots. Pure: the same input always gives the same drawing. */
export function drawLabel(label: TagLabel, format: LabelFormat, shopName: string, printer: PrinterSetup): LabelDrawing {
  return draw(format, printer, label.tagNo, [
    { text: label.tagNo, bold: true, big: true },
    { text: label.purityCode },
    ...(label.huids.length ? [{ text: huidText(label.huids) }] : []),
  ], weights(label, shopName, format.part2), false);
}

/** What the test label's code says: no category prefix is followed by letters alone, so no piece can ever have it. */
export const TEST_CODE = 'TEST';

/** The label to set up the printer with: real sizes, a ruler, and a code that is no piece. It is never counted. */
export function drawTestLabel(format: LabelFormat, printer: PrinterSetup): LabelDrawing {
  const mm = (n: number) => String(round2(n));
  return draw(format, printer, TEST_CODE, [
    { text: TEST_CODE, bold: true, big: true }, { text: `${printer.dpi} dpi` },
  ], [
    { text: `${mm(format.widthMm)} x ${mm(format.heightMm)} mm` },
    { text: `X ${mm(printer.shiftXMm)}  Y ${mm(printer.shiftYMm)}` },
  ], true);
}

function draw(format: LabelFormat, printer: PrinterSetup, code: string, first: Line[], second: Line[], ruler: boolean): LabelDrawing {
  const d = dotsPerMm(printer.dpi);
  const box = (p: LabelPart): LabelBox => ({ x: p.x * d, y: p.y * d, w: p.w * d, h: p.h * d });
  const [p1, p2] = [box(format.part1), box(format.part2)];
  const dots = moduleDots(format.part1, printer.dpi);
  const quiet = QR_QUIET * dots;
  const side = QR_SIZE * dots;
  // Whole dots: a code that starts between two dots gets blurred edges, whatever its module size.
  const x = Math.ceil(p1.x + quiet);
  const y = Math.round(p1.y + (p1.h - side) / 2);
  const beside: LabelBox = { x: x + side + quiet - EDGE_MM * d, y: p1.y, w: p1.x + p1.w - (x + side + quiet - EDGE_MM * d), h: p1.h };
  return {
    width: format.widthMm * d,
    height: format.heightMm * d,
    shiftX: Math.round(printer.shiftXMm * d),
    shiftY: Math.round(printer.shiftYMm * d),
    code: qrPath(qrCode(code), x, y, dots),
    codeBox: { x, y, w: side, h: side },
    moduleDots: dots,
    part1: { box: p1, texts: lines(first, beside, d) },
    part2: { box: p2, texts: lines(second, p2, d), turn: format.part2Turned ? `rotate(180 ${p2.x + p2.w / 2} ${p2.y + p2.h / 2})` : null },
    ruler: ruler ? drawRuler(format, d, [p1, p2], x + side + quiet) : null,
  };
}

/** Ticks every millimetre along the bottom (from the code's white border on) and up the right end of part 2. */
function drawRuler(format: LabelFormat, d: number, boxes: LabelBox[], from: number) {
  const [w, h] = [format.widthMm * d, format.heightMm * d];
  const tick = (mm: number) => (mm % 10 === 0 ? 1.8 : mm % 5 === 0 ? 1.2 : 0.6) * d;
  let path = '';
  const numbers: LabelText[] = [];
  for (let mm = Math.ceil(from / d); mm < format.widthMm; mm++) {
    path += `M${Math.round(mm * d)} ${h}v${-tick(mm)}`;
    if (mm % 10 === 0 && mm < format.widthMm - 3) numbers.push({ x: Math.round(mm * d + 0.3 * d), y: h - 0.8 * d, size: 1.6 * d, bold: false, text: String(mm), squeeze: null });
  }
  const right = Math.round((format.part2.x + format.part2.w) * d);
  for (let mm = 1; mm < format.heightMm; mm++) path += `M${right} ${Math.round(mm * d)}h${-tick(mm)}`;
  // The outline lies just inside, so that it is seen when the label sits right and gone on the side where it doesn't.
  return { lines: path, numbers, boxes: [{ x: 0, y: 0, w, h }, ...boxes].map((b) => ({ x: b.x + 1, y: b.y + 1, w: b.w - 2, h: b.h - 2 })) };
}
