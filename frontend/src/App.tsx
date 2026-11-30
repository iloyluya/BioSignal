import { Route, Routes, Link } from 'react-router-dom';
import { Layout } from './components/Layout';
import { EmptyState } from './components/ui';
import CommandCenter from './pages/CommandCenter';
import PatientDetail from './pages/PatientDetail';
import EcgMonitor from './pages/EcgMonitor';
import Patients from './pages/Patients';
import Sensors from './pages/Sensors';
import Alerts from './pages/Alerts';
import NetworkPage from './pages/Network';
import HistoryPage from './pages/History';
import Performance from './pages/Performance';

export default function App() {
  return (
    <Layout>
      <Routes>
        <Route path="/" element={<CommandCenter />} />
        <Route path="/ecg" element={<EcgMonitor />} />
        <Route path="/patients" element={<Patients />} />
        <Route path="/patients/:id" element={<PatientDetail />} />
        <Route path="/sensors" element={<Sensors />} />
        <Route path="/alerts" element={<Alerts />} />
        <Route path="/network" element={<NetworkPage />} />
        <Route path="/history" element={<HistoryPage />} />
        <Route path="/performance" element={<Performance />} />
        <Route path="*" element={<EmptyState title="Sayfa bulunamadı"><Link className="text-teal-300" to="/">Komuta merkezine dön</Link></EmptyState>} />
      </Routes>
    </Layout>
  );
}
