import { NgTemplateOutlet } from '@angular/common';
import { Component, input } from '@angular/core';
import { LabelDrawing } from '../label-layout';

/**
 * Labels as they are printed: one page each, one SVG each, 1 SVG unit = 1 printer dot. Used by the print and by the preview of
 * the set-up page, so what is seen there is what comes out.
 */
@Component({
  selector: 'app-label-sheet',
  imports: [NgTemplateOutlet],
  templateUrl: './label-sheet.html',
  styleUrl: './label-sheet.scss',
})
export class LabelSheet {
  readonly drawings = input.required<readonly LabelDrawing[]>();
  readonly widthMm = input.required<number>();
  readonly heightMm = input.required<number>();
}
