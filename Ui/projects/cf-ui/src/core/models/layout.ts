/**
 * Form layout (docs/cf-ui-design.md §3). Sections reference fields by name.
 * Enter order = section order, then field order: the same as DOM and visual order.
 */
export interface FormLayout {
  columns?: number;              // section columns side by side (default 1)
  sections: FormSection[];
}
export interface FormSection {
  title?: string;
  span?: number;                 // how many layout columns this section takes
  columns?: number;              // field grid columns inside the section (default 3)
  fields: (string | { name: string; span?: number; newRow?: boolean })[];
}

/** Field names of a layout in Enter order. */
export function layoutFieldNames(layout: FormLayout): string[] {
  return layout.sections.flatMap((s) => s.fields.map((f) => (typeof f === 'string' ? f : f.name)));
}
