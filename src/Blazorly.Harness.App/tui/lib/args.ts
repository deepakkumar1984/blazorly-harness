export interface TuiRunOptions {
  url: string;
  token?: string;
  continue: boolean;
  resume?: string;
  model?: string;
  permission?: string;
  effort?: string;
  workspace?: string;
  noColor: boolean;
}

export type ParseTuiArgsResult =
  | { kind: 'run'; options: TuiRunOptions }
  | { kind: 'help' }
  | { kind: 'error'; message: string };

function takeValue(argv: string[], index: number): { value: string | null; next: number } {
  const next = argv[index + 1];
  if (next === undefined || next.startsWith('-')) return { value: null, next: index };
  return { value: next, next: index + 1 };
}

/**
 * Parses the terminal-sidecar arguments. The .NET launcher supplies --url for an embedded
 * host, while the same parser also accepts --url directly for an existing host.
 */
export function parseTuiArgs(argv: string[]): ParseTuiArgsResult {
  let url: string | undefined;
  let token: string | undefined;
  let resume: string | undefined;
  let model: string | undefined;
  let permission: string | undefined;
  let effort: string | undefined;
  let workspace: string | undefined;
  let shouldContinue = false;
  let noColor = Boolean(process.env.NO_COLOR);

  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i]!;
    switch (arg) {
      case '--help':
      case '-h':
        return { kind: 'help' };
      case '--continue':
      case '-c':
        shouldContinue = true;
        break;
      case '--new':
        shouldContinue = false;
        resume = undefined;
        break;
      case '--resume': {
        const { value, next } = takeValue(argv, i);
        if (!value) return { kind: 'error', message: '--resume needs a session id' };
        resume = value.trim();
        i = next;
        break;
      }
      case '--model': {
        const { value, next } = takeValue(argv, i);
        if (!value) return { kind: 'error', message: '--model needs <provider/model>' };
        model = value.trim();
        i = next;
        break;
      }
      case '--permission': {
        const { value, next } = takeValue(argv, i);
        if (!value) return { kind: 'error', message: '--permission needs a preset' };
        permission = value.trim();
        i = next;
        break;
      }
      case '--effort': {
        const { value, next } = takeValue(argv, i);
        if (!value) return { kind: 'error', message: '--effort needs a level' };
        effort = value.trim();
        i = next;
        break;
      }
      case '--workspace':
      case '--cwd': {
        const { value, next } = takeValue(argv, i);
        if (!value) return { kind: 'error', message: `${arg} needs a folder path` };
        workspace = value;
        i = next;
        break;
      }
      case '--url': {
        const { value, next } = takeValue(argv, i);
        if (!value) return { kind: 'error', message: '--url needs an http(s) URL' };
        url = value.replace(/\/+$/, '');
        i = next;
        break;
      }
      case '--token': {
        const { value, next } = takeValue(argv, i);
        if (!value) return { kind: 'error', message: '--token needs a value' };
        token = value;
        i = next;
        break;
      }
      case '--no-color':
        noColor = true;
        break;
      default:
        return { kind: 'error', message: `unknown argument '${arg}'` };
    }
  }

  if (shouldContinue && resume) return { kind: 'error', message: 'use either --continue or --resume <id>, not both' };
  if (!url) return { kind: 'error', message: 'missing --url (launch through `blazorly tui`)' };
  if (!/^https?:\/\//i.test(url)) return { kind: 'error', message: `invalid --url '${url}'` };
  if (token && !url) return { kind: 'error', message: '--token only applies together with --url' };
  return {
    kind: 'run',
    options: {
      url,
      token,
      continue: shouldContinue,
      resume,
      model,
      permission,
      effort,
      workspace,
      noColor,
    },
  };
}

export const TUI_USAGE = `Usage: blazorly tui [options]

An Ink (React) terminal UI over the same Blazorly session API as the web app.
The folder you run it from becomes the workspace; there is no workspace picker.
Inside, /help lists commands and keys.

Options:
  -c, --continue             resume the newest session in this workspace
      --resume <id>          resume a specific session
      --new                  start a new session (default)
      --model <provider/model>  switch the model route before the first turn
      --permission <preset>  read-only | workspace-write | full-access
      --effort <level>       reasoning effort for the session model
      --workspace <path>     use this folder instead of the current one
      --url <url>            connect to an already-running Blazorly host
      --token <token>        bearer token for --url (loopback needs none)
      --no-color             omit color (also honors NO_COLOR)
      --help                 show this help`;
