import js from '@eslint/js';
import globals from 'globals';

export default [
    {
        ignores: ['node_modules/'],
    },
    js.configs.recommended,
    {
        files: ['**/*.js'],
        languageOptions: {
            ecmaVersion: 2022,
            sourceType: 'script',
            globals: {
                ...globals.browser,
                marked: 'readonly',
            },
        },
        rules: {
            'no-unused-vars': ['warn', { argsIgnorePattern: '^_' }],
            'no-var': 'error',
            'prefer-const': 'warn',
            eqeqeq: ['error', 'always'],
            curly: ['error', 'multi-line'],
        },
    },
    {
        files: ['eslint.config.mjs'],
        languageOptions: { sourceType: 'module', globals: globals.node },
    },
];
