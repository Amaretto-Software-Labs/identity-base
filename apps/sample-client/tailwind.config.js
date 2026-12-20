/** @type {import('tailwindcss').Config} */
export default {
  content: [
    './index.html',
    '../shared/passkeys/**/*.{ts,tsx}',
    './src/**/*.{ts,tsx}',
  ],
  theme: {
    extend: {},
  },
  plugins: [],
}
