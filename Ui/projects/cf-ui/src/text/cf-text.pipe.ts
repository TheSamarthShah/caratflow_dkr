import { Pipe, PipeTransform, inject } from '@angular/core';
import { CF_TEXT_RESOLVER } from '@cf/ui/core';

/**
 * {{ 'GROSS_WT' | cfText }}: resolves a text code through the app's CF_TEXT_RESOLVER.
 *
 * pure: false because the resolver can return new text for the same code (language
 * switch, message bundle loaded after boot) and Angular can't see that from the arguments.
 * The cost is one dictionary lookup per check of the view.
 */
@Pipe({ name: 'cfText', pure: false })
export class CfTextPipe implements PipeTransform {
  private readonly resolve = inject(CF_TEXT_RESOLVER);

  transform(code: string | null | undefined, params?: Record<string, unknown>): string {
    return code ? this.resolve(code, params) : '';
  }
}
