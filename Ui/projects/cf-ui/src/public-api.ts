/*
 * Primary entry point of @cf/ui. The builder requires one ('.'), but import from the
 * sub-entry points instead, so an app only pulls in what it uses:
 *   @cf/ui/core     models, engine, tokens (plain TS)
 *   @cf/ui/text     cfText pipe
 *   @cf/ui/date     DateOnlyAdapter
 *   @cf/ui/actions  ScreenActionRegistry, keyHints
 *   @cf/ui/editors  built-in field editors, cf-lookup
 *   @cf/ui/form     cf-form
 *   @cf/ui/grid     cf-grid
 *   @cf/ui/shell    cf-app-shell, cf-status-bar
 *   @cf/ui/feedback cf-banner, cf-error-summary
 *   @cf/ui/templates cf-screen-host, cf-master-screen, cf-report-screen (JSON-configured)
 */
export const CF_UI_VERSION = '0.0.1';
