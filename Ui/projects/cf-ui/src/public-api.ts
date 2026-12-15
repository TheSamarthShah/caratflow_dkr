/*
 * Primary entry point of @cf/ui. The builder requires one ('.'), but import from the
 * sub-entry points instead, so an app only pulls in what it uses:
 *   @cf/ui/core     models, engine, tokens (plain TS)
 *   @cf/ui/text     cfText pipe
 *   @cf/ui/date     DateOnlyAdapter
 *   @cf/ui/actions  ScreenActionRegistry
 */
export const CF_UI_VERSION = '0.0.1';
