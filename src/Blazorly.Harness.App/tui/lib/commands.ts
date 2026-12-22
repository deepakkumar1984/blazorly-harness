import type {ModelInfoDto, SettingsSnapshot, SlashCommand} from '../../src/api/types';

export const LOCAL_COMMANDS: SlashCommand[] = [
  {name: '/new', args: '', description: 'start a new session in this workspace'},
  {name: '/resume', args: '[id]', description: 'pick a session in this workspace, or resume by id'},
  {name: '/sessions', args: '', description: 'pick from saved sessions in this workspace'},
  {name: '/model', args: '[provider/model]', description: 'pick a configured model or switch the route'},
  {name: '/permission', args: '[preset]', description: "pick or switch this session's permission preset"},
  {name: '/effort', args: '[level]', description: 'pick or switch reasoning effort'},
  {name: '/tasks', args: '', description: 'show the session task list'},
  {name: '/agents', args: '', description: 'show delegated agents'},
  {name: '/status', args: '', description: 'show status, context, usage and session stats'},
  {name: '/pending', args: '', description: 'answer a pending question or approval'},
  {name: '/thinking', args: '', description: 'expand or collapse all thought-process blocks' },
  {name: '/stop', args: '', description: 'stop the running turn'},
  {name: '/earlier', args: '', description: 'load 1000 earlier transcript entries'},
  {name: '/help', args: '', description: 'show all commands and keyboard shortcuts'},
  {name: '/quit', args: '', description: 'exit the terminal UI'},
  {name: '/exit', args: '', description: 'exit the terminal UI'},
];

export const PERMISSION_CHOICES = [
  {id: 'full-access', label: 'Full access', description: 'Tools run directly on this machine with full access.'},
  {id: 'workspace-write', label: 'Workspace write', description: 'Writes are confined to the workspace folder.'},
  {id: 'read-only', label: 'Read only', description: 'Denies file writes and mutating shell commands.'},
] as const;

export interface ModelChoice {
  provider: string;
  providerName: string;
  model: ModelInfoDto;
}

export function mergeCommands(server: SlashCommand[]): SlashCommand[] {
  const merged: SlashCommand[] = [];
  const seen = new Set<string>();
  for (const command of [...LOCAL_COMMANDS, ...server]) {
    const key = command.name.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    merged.push(command);
  }
  return merged;
}

export function splitCommand(content: string): {name: string; args: string} {
  const trimmed = content.trim();
  const firstSpace = trimmed.search(/\s/);
  return firstSpace < 0
    ? {name: trimmed.toLowerCase(), args: ''}
    : {name: trimmed.slice(0, firstSpace).toLowerCase(), args: trimmed.slice(firstSpace + 1).trim()};
}

export function commandSuggestions(input: string, commands: SlashCommand[]): SlashCommand[] {
  if (!input.startsWith('/') || /\s/.test(input)) return [];
  const prefix = input.toLowerCase();
  return commands.filter(command => command.name.toLowerCase().startsWith(prefix));
}

export function isExactCommandInput(input: string, commands: SlashCommand[]): boolean {
  const text = input.trim().toLowerCase();
  return commandSuggestions(text, commands).some(command => command.name.toLowerCase() === text);
}

export function parseModelRoute(value: string | null | undefined): {provider: string; model: string} | null {
  if (!value) return null;
  const slash = value.indexOf('/');
  if (slash <= 0 || slash === value.length - 1) return null;
  const provider = value.slice(0, slash).trim();
  const model = value.slice(slash + 1).trim();
  return provider && model ? {provider, model} : null;
}

export function modelChoices(settings: SettingsSnapshot | null, filter = ''): ModelChoice[] {
  if (!settings) return [];
  const needle = filter.trim().toLowerCase();
  const choices: ModelChoice[] = [];
  for (const provider of settings.providers) {
    for (const model of provider.models) {
      if (
        needle &&
        !provider.displayName.toLowerCase().includes(needle) &&
        !provider.id.toLowerCase().includes(needle) &&
        !model.id.toLowerCase().includes(needle) &&
        !model.name.toLowerCase().includes(needle)
      ) {
        continue;
      }
      choices.push({provider: provider.id, providerName: provider.displayName, model});
    }
  }
  return choices;
}

export function findConfiguredModel(settings: SettingsSnapshot | null, provider: string, model: string): ModelChoice | null {
  return (
    modelChoices(settings).find(choice => choice.provider === provider && choice.model.id === model) ?? null
  );
}

export function orderedDelegations(
  snapshot: {delegations: Array<{isInProgress: boolean; startedAt: number; startedSeq: number}>} | null,
): number[] {
  if (!snapshot) return [];
  return snapshot.delegations
    .map((_, index) => index)
    .sort((a, b) => {
      const da = snapshot.delegations[a]!;
      const db = snapshot.delegations[b]!;
      if (da.isInProgress !== db.isInProgress) return da.isInProgress ? -1 : 1;
      if (da.startedAt !== db.startedAt) return db.startedAt - da.startedAt;
      return db.startedSeq - da.startedSeq;
    });
}

export function effortChoices(snapshot: {route: {supportedEfforts: string[]}} | null): string[] {
  const result = ['default'];
  for (const effort of snapshot?.route.supportedEfforts ?? []) {
    if (!result.some(existing => existing.toLowerCase() === effort.toLowerCase())) result.push(effort);
  }
  return result;
}

export function filterSessions<T extends {title: string; id: string}>(sessions: T[], filter: string): T[] {
  const needle = filter.trim().toLowerCase();
  if (!needle) return sessions;
  return sessions.filter(
    session => session.title.toLowerCase().includes(needle) || session.id.toLowerCase().includes(needle),
  );
}

export const SPINNER_FRAMES = ['⠋', '⠙', '⠹', '⠸', '⠼', '⠴', '⠦', '⠧', '⠇', '⠏'];
