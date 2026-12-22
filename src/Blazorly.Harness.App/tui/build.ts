import {mkdirSync} from 'node:fs';
import path from 'node:path';

/**
 * Builds the Ink terminal UI as a single-file sidecar with Bun's compiler.
 * Usage: bun run tui/build.ts [--target=bun-linux-x64] [--outfile=/path/to/blazorly-tui]
 */
const args = process.argv.slice(2);
const target = args.find(arg => arg.startsWith('--target='))?.slice('--target='.length);
const outArg = args.find(arg => arg.startsWith('--outfile='))?.slice('--outfile='.length);
const defaultName = process.platform === 'win32' ? 'blazorly-tui.exe' : 'blazorly-tui';
const outfile = outArg
  ? path.resolve(outArg)
  : path.resolve(import.meta.dir, '..', 'tui-dist', defaultName);

mkdirSync(path.dirname(outfile), {recursive: true});
const command = [
  'bun',
  'build',
  path.resolve(import.meta.dir, 'index.tsx'),
  '--compile',
  `--outfile=${outfile}`,
];
if (target) command.push(`--target=${target}`);
console.log(`==> building Ink TUI sidecar${target ? ` (${target})` : ''} -> ${outfile}`);
const result = Bun.spawnSync(command, {stdout: 'inherit', stderr: 'inherit'});
process.exit(result.exitCode ?? 1);
