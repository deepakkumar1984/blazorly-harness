import {render} from 'ink';
import {TuiApp} from './TuiApp';
import {createInkTuiClient} from './lib/http';
import type {TuiRunOptions} from './lib/args';

export async function runInkTui(options: TuiRunOptions): Promise<number> {
  const client = createInkTuiClient(options.url, options.token);
  const metaRef: {current: {id: string; title: string} | null} = {current: null};
  let signalCode: number | null = null;

  const app = render(
    <TuiApp
      client={client}
      options={options}
      onSessionMeta={value => {
        metaRef.current = value;
      }}
    />,
    {
      alternateScreen: true,
      exitOnCtrlC: false,
      patchConsole: false,
      kittyKeyboard: {mode: 'auto'},
      maxFps: 60,
    },
  );

  const stopForSignal = (code: number): void => {
    signalCode = code;
    app.unmount();
  };
  const onSigInt = (): void => stopForSignal(130);
  const onSigTerm = (): void => stopForSignal(143);
  process.once('SIGINT', onSigInt);
  process.once('SIGTERM', onSigTerm);
  try {
    await app.waitUntilExit();
  } finally {
    process.off('SIGINT', onSigInt);
    process.off('SIGTERM', onSigTerm);
  }

  const meta = metaRef.current;
  if (meta) {
    const {id, title} = meta;
    // Let Ink finish restoring the primary screen before writing the resume hint.
    await new Promise(resolve => setTimeout(resolve, 40));
    process.stdout.write(`\nSession ${id} · ${title.replace(/\s+/g, ' ')}\nContinue here: blazorly tui --resume ${id}\n`);
  }
  return signalCode ?? 0;
}
