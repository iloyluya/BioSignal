/** @type {import('tailwindcss').Config} */
export default {
  content: ['./index.html', './src/**/*.{ts,tsx}'],
  theme: {
    extend: {
      colors: {
        slate: { 100: '#322137', 200: '#442e49', 300: '#543956', 400: '#624764', 500: '#715570', 600: '#785d77' },
        teal: { 200: '#763657', 300: '#88345f', 400: '#ad477c', 500: '#be6895' },
        emerald: { 300: '#216b56', 400: '#28765d', 500: '#4e9b7f' },
        amber: { 300: '#884d0c', 400: '#af6a19', 500: '#c58b3d' },
        sky: { 200: '#295d85', 300: '#29648f', 400: '#3679a6', 500: '#649cc1' },
        indigo: { 200: '#573980', 300: '#674693', 400: '#7550a5', 500: '#9d7bc2' },
        ink: {
          950: '#fdf1f6',
          900: '#f9e5ee',
          850: '#fffafb',
          800: '#faedf6',
          700: '#eddae8',
          600: '#dfc4d8',
          500: '#c7a4bf',
        },
        vital: {
          hr: '#a63b70',
          ecg: '#a54374',
          spo2: '#246a9c',
          rr: '#23796c',
          temp: '#714ca5',
        },
        alert: {
          400: '#a61e45',
          500: '#ca365c',
          600: '#e11d48',
        },
      },
      fontFamily: {
        sans: ['Inter', 'system-ui', 'Segoe UI', 'sans-serif'],
        mono: ['"JetBrains Mono"', 'Consolas', 'monospace'],
      },
      boxShadow: {
        glow: '0 0 0 1px rgba(173,71,124,.22), 0 10px 30px -14px rgba(173,71,124,.35)',
        critical: '0 0 0 1px rgba(244,63,94,.55), 0 0 28px -6px rgba(244,63,94,.55)',
      },
      keyframes: {
        'fade-in': { from: { opacity: 0, transform: 'translateY(4px)' }, to: { opacity: 1, transform: 'none' } },
        'critical-pulse': {
          '0%,100%': { boxShadow: '0 0 0 1px rgba(244,63,94,.6), 0 0 18px -6px rgba(244,63,94,.5)' },
          '50%': { boxShadow: '0 0 0 1px rgba(244,63,94,.95), 0 0 34px -4px rgba(244,63,94,.75)' },
        },
        beat: { '0%,100%': { transform: 'scale(1)' }, '15%': { transform: 'scale(1.25)' } },
      },
      animation: {
        'fade-in': 'fade-in .25s ease-out both',
        'critical-pulse': 'critical-pulse 1.4s ease-in-out infinite',
        beat: 'beat .9s ease-out infinite',
      },
    },
  },
  plugins: [],
};
