export interface MobilePalette {
  mode: 'dark' | 'light';
  bg: string;
  surface: string;
  card: string;
  border: string;
  text: string;
  textMuted: string;
  primary: string;
  primaryText: string;
  accent: string;
  success: string;
  warning: string;
  danger: string;
  terminalBg: string;
  terminalText: string;
}

export const OBSIDIAN_PALETTE: MobilePalette = {
  mode: 'dark',
  bg: '#0b0b0e',
  surface: '#121217',
  card: '#18181f',
  border: '#272732',
  text: '#f4f4f6',
  textMuted: '#8e8e9c',
  primary: '#f4f4f6',
  primaryText: '#0b0b0e',
  accent: '#3b82f6',
  success: '#10b981',
  warning: '#f59e0b',
  danger: '#ef4444',
  terminalBg: '#09090b',
  terminalText: '#e4e4e7',
};

export const PAPER_PALETTE: MobilePalette = {
  mode: 'light',
  bg: '#f7f7f5',
  surface: '#efefec',
  card: '#ffffff',
  border: '#e2e2dd',
  text: '#141416',
  textMuted: '#686873',
  primary: '#18181b',
  primaryText: '#ffffff',
  accent: '#2563eb',
  success: '#059669',
  warning: '#d97706',
  danger: '#dc2626',
  terminalBg: '#0d0d0f',
  terminalText: '#e5e5e5',
};
