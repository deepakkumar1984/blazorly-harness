#!/usr/bin/env bun
import {parseTuiArgs, TUI_USAGE} from './lib/args';

const parsed = parseTuiArgs(process.argv.slice(2));
if (parsed.kind === 'help') {
  console.log(TUI_USAGE);
  process.exit(0);
}
if (parsed.kind === 'error') {
  console.error(`blazorly tui: ${parsed.message}`);
  console.error(TUI_USAGE);
  process.exit(1);
}

if (!process.stdin.isTTY || !process.stdout.isTTY) {
  console.error('blazorly tui needs an interactive terminal (stdin and stdout are redirected).');
  console.error('  Use `blazorly run "task"` for headless prompts, or run this command in a terminal.');
  process.exit(1);
}

if (parsed.options.noColor) process.env.NO_COLOR = '1';

const {runInkTui} = await import('./runner');
process.exitCode = await runInkTui(parsed.options);
