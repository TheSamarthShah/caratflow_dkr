import { ApplicationConfig, ErrorHandler, inject, provideAppInitializer, provideBrowserGlobalErrorListeners, provideZonelessChangeDetection } from '@angular/core';
import { provideRouter, TitleStrategy, withComponentInputBinding, withNavigationErrorHandler } from '@angular/router';
import { routes } from './app.routes';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { apiInterceptor } from './core/interceptors/api.interceptor';
import { MessageService } from './core/services/message.service';
import { SessionService } from './core/auth/session.service';
import { MAT_RIPPLE_GLOBAL_OPTIONS, MATERIAL_ANIMATIONS } from '@angular/material/core';
import { provideCfUi } from './cf-ui.providers';
import { PageTitle } from './core/services/page-title';
import { GlobalClientErrorHandler } from './core/handlers/global-error.handler';
import { NewVersionNotice } from './core/services/new-version-notice';

export const appConfig: ApplicationConfig = {
  providers: [provideBrowserGlobalErrorListeners(),provideZonelessChangeDetection(),
    // withNavigationErrorHandler: runs (in an injection context) for every failed navigation. A screen whose code
    // can't be loaded (a new version was installed) shows the Reload notice; other errors still reach the ErrorHandler.
    provideRouter(routes, withComponentInputBinding(), withNavigationErrorHandler((e) => void inject(NewVersionNotice).report(e.error))),
    // The tab title from each route's `title` message key: "Bill · CaratFlow" (core/services/page-title.ts).
    { provide: TitleStrategy, useExisting: PageTitle },
    provideHttpClient(withInterceptors([apiInterceptor])),
    provideAppInitializer(() => inject(MessageService).init()),
    // A reload keeps the user signed in: a fresh access token from the HttpOnly refresh cookie.
    provideAppInitializer(() => inject(SessionService).restore()),
    // mat-form-field defaults (outline, dynamic subscript) are NOT set here: importing their token at start pulls
    // form-field and @angular/forms into the initial bundle. The two library components that use mat-form-field
    // provide them (provideCfFormFieldDefaults in @cf/ui/editors).
    // No motion in the working area (docs/design-system/README.md "Motion"): on a slow counter PC
    // an animation reads as lag. Ripples off everywhere, and Material's open/close animations off,
    // so menus, select panels, datepickers and dialogs appear instantly.
    { provide: MAT_RIPPLE_GLOBAL_OPTIONS, useValue: { disabled: true } },
    { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
    provideCfUi(),
    // Logs unhandled errors once, shows the Reload notice for a screen that can't load, never loops (handlers/).
    { provide: ErrorHandler, useClass: GlobalClientErrorHandler },
],
};
