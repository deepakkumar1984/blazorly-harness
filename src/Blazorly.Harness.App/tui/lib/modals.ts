import type {PendingInteraction, SessionSummary} from '../../src/api/types';

export type ModalState =
  | {type: 'help'}
  | {type: 'status'}
  | {type: 'model'; filter: string; index: number; error?: string}
  | {type: 'sessions'; filter: string; index: number; sessions: SessionSummary[]; error?: string}
  | {type: 'permission'; index: number; error?: string}
  | {type: 'effort'; index: number; error?: string}
  | {
      type: 'interaction';
      interaction: PendingInteraction;
      index: number;
      questionIndex: number;
      answers: Record<string, string[]>;
      editingOther: boolean;
      otherText: string;
      error?: string;
    };

export function interactionModal(interaction: PendingInteraction): ModalState {
  const questions = interaction.questions ?? [];
  return {
    type: 'interaction',
    interaction,
    index: 0,
    questionIndex: 0,
    answers: {},
    editingOther: (questions[0]?.options?.length ?? 0) === 0,
    otherText: '',
  };
}
