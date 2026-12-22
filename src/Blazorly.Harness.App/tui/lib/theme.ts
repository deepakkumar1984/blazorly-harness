export type UITone = 'default' | 'dim' | 'accent' | 'success' | 'warning' | 'danger';

export function toneColor(tone: UITone | string): string | undefined {
  switch (tone) {
    case 'accent':
      return 'cyan';
    case 'success':
      return 'green';
    case 'warning':
      return 'yellow';
    case 'danger':
      return 'red';
    case 'dim':
    case 'default':
    default:
      return undefined;
  }
}

export function typeTone(value: unknown): UITone {
  return value === 'success' || value === 'warning' || value === 'danger' || value === 'accent' || value === 'dim'
    ? value
    : 'default';
}

export function formatSandbox(mode: string | null | undefined): string {
  return mode || 'full-access';
}
