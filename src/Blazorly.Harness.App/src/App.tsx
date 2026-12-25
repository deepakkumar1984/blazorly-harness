import { useEffect } from 'react';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { AppShell } from '@/components/layout/AppShell';
import { UnlockGate } from '@/components/remote/UnlockGate';
import { Toaster } from '@/components/ui/sonner';
import { TooltipProvider } from '@/components/ui/tooltip';
import { CodeGraphPage } from '@/pages/CodeGraphPage';
import { CodePage } from '@/pages/CodePage';
import { HomePage } from '@/pages/HomePage';
import { InboxPage } from '@/pages/InboxPage';
import { SessionPage } from '@/pages/SessionPage';
import { SettingsPage } from '@/pages/SettingsPage';
import { applyAppearanceToDocument, useAppearanceStore } from '@/stores/appearance';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      staleTime: 2_000,
      refetchOnWindowFocus: true,
    },
  },
});

function AppearanceSync() {
  const surface = useAppearanceStore((s) => s.surface);
  const accent = useAppearanceStore((s) => s.accent);
  const textSize = useAppearanceStore((s) => s.textSize);
  const reducedMotion = useAppearanceStore((s) => s.reducedMotion);

  useEffect(() => {
    applyAppearanceToDocument({ surface, accent, textSize, reducedMotion });
  }, [surface, accent, textSize, reducedMotion]);

  return null;
}

export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={300}>
        <AppearanceSync />
        <BrowserRouter>
          <UnlockGate>
            <Routes>
              <Route element={<AppShell />}>
                <Route path="/" element={<HomePage />} />
                <Route path="/session/:sessionId" element={<SessionPage />} />
                <Route path="/code" element={<CodePage />} />
                <Route path="/graph" element={<CodeGraphPage />} />
                <Route path="/inbox" element={<InboxPage />} />
                <Route path="/settings" element={<SettingsPage />} />
                <Route path="*" element={<Navigate to="/" replace />} />
              </Route>
            </Routes>
          </UnlockGate>
        </BrowserRouter>
        <Toaster />
      </TooltipProvider>
    </QueryClientProvider>
  );
}
