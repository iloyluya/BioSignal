import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter } from 'react-router-dom';
import App from './App';
import { RealtimeProvider } from './lib/realtime';
import { ToastProvider } from './components/ui';
import './index.css';

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <BrowserRouter>
      <RealtimeProvider>
        <ToastProvider>
          <App />
        </ToastProvider>
      </RealtimeProvider>
    </BrowserRouter>
  </StrictMode>,
);
