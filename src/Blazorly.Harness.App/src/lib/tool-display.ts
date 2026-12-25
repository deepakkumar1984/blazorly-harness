const TOOL_NAMES: Record<string, string> = {
  ask_user_question: 'Ask a question',
  attachments: 'Attachments',
  bash: 'Run command',
  code_graph: 'Code graph',
  edit: 'Edit file',
  exit_plan_mode: 'Plan review',
  glob: 'Find files',
  goal: 'Goal',
  goals: 'Goals',
  grep: 'Search files',
  hooks: 'Hooks',
  job: 'Background job',
  jobs: 'Background jobs',
  lsp: 'Code navigation',
  ralph: 'Repeat loop',
  read: 'Read file',
  read_image: 'Read image',
  receipt: 'Change receipt',
  receipts: 'Change receipts',
  report: 'Report',
  run_code: 'Run code',
  run_remote: 'Remote command',
  schedule: 'Reminder',
  session_history: 'Session history',
  skill: 'Skill',
  skills: 'Skills',
  subagent: 'Subagent',
  swarm: 'Swarm',
  team: 'Teammate',
  team_task: 'Team task',
  terminal: 'Terminal',
  tmux: 'Terminal context',
  todo_write: 'Task list',
  tool_invoke: 'Use a tool',
  tool_search: 'Find a tool',
  web: 'Web',
  web_fetch: 'Read web page',
  web_search: 'Web search',
  workflow: 'Workflow',
  write: 'Write file',
};

// These tools carry a purpose-written description: what the action means for the user,
// not just the object it touches. Everything else uses its object (file name, query,
// URL, job id) as the summary, skipping boilerplate descriptions such as "web search".
const DESCRIPTION_FIRST = new Set([
  'ask_user_question',
  'bash',
  'goal',
  'goals',
  'ralph',
  'report',
  'run_code',
  'subagent',
  'swarm',
  'team',
  'todo_write',
]);

interface ToolDisplayInput {
  toolName?: string | null;
  callView?: {
    title?: string | null;
    description?: string | null;
  } | null;
}

function asWords(value: string): string {
  return value
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/[_-]+/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
}

function capitalize(value: string): string {
  return value.length > 0 ? value[0].toUpperCase() + value.slice(1) : value;
}

export function getToolDisplayName(toolName?: string | null): string {
  const id = toolName?.trim() ?? '';
  if (!id) return 'Tool';
  if (TOOL_NAMES[id]) return TOOL_NAMES[id];

  if (id.startsWith('mcp__')) {
    const [, server, ...toolParts] = id.split('__');
    const serverName = capitalize(asWords(server ?? ''));
    const action = capitalize(asWords(toolParts.join(' ')));
    if (action) return serverName ? `${serverName} · ${action}` : action;
  }

  return capitalize(asWords(id)) || 'Tool';
}

export function getToolDisplaySummary(node: ToolDisplayInput): string {
  const title = (node.callView?.title ?? '').replace(/\s+/g, ' ').trim();
  const description = (node.callView?.description ?? '').replace(/\s+/g, ' ').trim();
  const preferDescription = DESCRIPTION_FIRST.has(node.toolName ?? '');
  return preferDescription ? description || title : title || description;
}
