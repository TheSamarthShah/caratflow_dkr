import { EntityDef, FieldDef, FormLayout } from '@cf/ui/core';

const own = (name: string, label: string): FieldDef => ({
  name, label, type: 'number', scale: 1, min: 0, suffix: 'UNIT_MM',
  required: true, access: 'read', rules: [{ when: { field: 'preset', in: ['OWN'] }, then: { access: 'edit' } }],
});

/** The shop's label. The numbers of a ready-made size are shown but can't be changed. The server checks them all again. */
export const LABEL_SHOP: EntityDef = {
  name: 'labelShop',
  rowKey: 'branchId',
  fields: [
    {
      name: 'preset', label: 'LABEL_PRESET', type: 'select', required: true,
      options: [
        { code: '100X15', label: 'LABEL_PRESET_100X15' },
        { code: '81X12', label: 'LABEL_PRESET_81X12' },
        { code: '66X10', label: 'LABEL_PRESET_66X10' },
        { code: 'OWN', label: 'LABEL_PRESET_OWN' },
      ],
    },
    { name: 'shopName', label: 'LABEL_SHOP_NAME', type: 'text', maxLength: 24, hint: 'LABEL_SHOP_NAME_HINT' },
    { name: 'gapMm', label: 'LABEL_GAP', type: 'number', scale: 1, min: 0, required: true, suffix: 'UNIT_MM', hint: 'LABEL_GAP_HINT' },
    { name: 'part2Turned', label: 'LABEL_PART2_TURNED', type: 'checkbox' },
    own('widthMm', 'LABEL_WIDTH'), own('heightMm', 'LABEL_HEIGHT'),
    own('part1X', 'LABEL_PART1_X'), own('part1Y', 'LABEL_PART1_Y'), own('part1W', 'LABEL_PART1_W'), own('part1H', 'LABEL_PART1_H'),
    own('part2X', 'LABEL_PART2_X'), own('part2Y', 'LABEL_PART2_Y'), own('part2W', 'LABEL_PART2_W'), own('part2H', 'LABEL_PART2_H'),
  ],
};
export const LABEL_SHOP_LAYOUT: FormLayout = {
  sections: [{
    columns: 4,
    fields: ['preset', 'shopName', 'gapMm', 'part2Turned', 'widthMm', 'heightMm', 'part1X', 'part1Y', 'part1W', 'part1H', 'part2X', 'part2Y', 'part2W', 'part2H'],
  }],
};

/** The printer beside this PC: kept in this browser only. */
export const LABEL_PC: EntityDef = {
  name: 'labelPc',
  rowKey: 'dpi',
  fields: [
    {
      name: 'dpi', label: 'LABEL_DPI', type: 'select', required: true, hint: 'LABEL_DPI_HINT',
      options: [{ code: '203', label: 'LABEL_DPI_203' }, { code: '300', label: 'LABEL_DPI_300' }],
    },
    { name: 'shiftXMm', label: 'LABEL_SHIFT_X', type: 'number', scale: 2, min: -5, max: 5, suffix: 'UNIT_MM', hint: 'LABEL_SHIFT_X_HINT' },
    { name: 'shiftYMm', label: 'LABEL_SHIFT_Y', type: 'number', scale: 2, min: -5, max: 5, suffix: 'UNIT_MM', hint: 'LABEL_SHIFT_Y_HINT' },
  ],
};
export const LABEL_PC_LAYOUT: FormLayout = { sections: [{ columns: 3, fields: ['dpi', 'shiftXMm', 'shiftYMm'] }] };
