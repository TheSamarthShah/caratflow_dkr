// @ts-check
const eslint = require('@eslint/js');
const { defineConfig } = require('eslint/config');
const tseslint = require('typescript-eslint');
const angular = require('angular-eslint');

module.exports = defineConfig([
  {
    ignores: ['dist/**', 'out-tsc/**', '.angular/**'],
  },
  {
    files: ['**/*.ts'],
    extends: [
      eslint.configs.recommended,
      tseslint.configs.recommended,
      tseslint.configs.stylistic,
      angular.configs.tsRecommended,
    ],
    processor: angular.processInlineTemplates,
    rules: {
      '@angular-eslint/directive-selector': ['error', { type: 'attribute', prefix: 'app', style: 'camelCase' }],
      '@angular-eslint/component-selector': ['error', { type: 'element', prefix: 'app', style: 'kebab-case' }],
      // A leading '_' marks a parameter that must exist (to match an interface or base class) but isn't used.
      '@typescript-eslint/no-unused-vars': ['error', { argsIgnorePattern: '^_' }],
    },
  },
  {
    files: ['**/*.html'],
    extends: [angular.configs.templateRecommended, angular.configs.templateAccessibility],
  },

  // ---- @cf/ui library: general-purpose, must never depend on CaratFlow ----
  {
    files: ['projects/cf-ui/**/*.ts'],
    rules: {
      '@angular-eslint/directive-selector': ['error', { type: 'attribute', prefix: 'cf', style: 'camelCase' }],
      '@angular-eslint/component-selector': ['error', { type: 'element', prefix: 'cf', style: 'kebab-case' }],
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              // A regex, not a glob: glob patterns can't match relative paths that
              // climb out with '../', which is exactly how an import of the app would look.
              regex: '(^|/)src/(app|environments)(/|$)',
              message: '@cf/ui must stay app-free. Add an injection token in @cf/ui/core and wire it in src/app/cf-ui.providers.ts.',
            },
          ],
        },
      ],
    },
  },
]);
