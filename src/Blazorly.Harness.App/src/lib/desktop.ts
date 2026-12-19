export interface BlazorlyDesktopBridge {
  isDesktop: boolean;
  platform: string;
  getInfo: () => Promise<unknown>;
  getServerStatus: () => Promise<unknown>;
  onServerStatus: (cb: (status: unknown) => void) => () => void;
  restartServer: () => Promise<void>;
  enableRemote: () => Promise<{ ok: boolean; restarting?: boolean; error?: string }>;
  disableRemote: () => Promise<{ ok: boolean; restarting?: boolean; error?: string }>;
  openLogs: () => Promise<void>;
  copyDiagnostics: () => Promise<void>;
  openExternal: (url: string) => Promise<void>;
  quit: () => void;
}

declare global {
  interface Window {
    blazorlyDesktop?: BlazorlyDesktopBridge;
  }
}

export function getDesktopBridge(): BlazorlyDesktopBridge | null {
  return typeof window !== 'undefined' && window.blazorlyDesktop?.isDesktop ? window.blazorlyDesktop : null;
}

export function isDesktopApp(): boolean {
  return getDesktopBridge() !== null;
}
