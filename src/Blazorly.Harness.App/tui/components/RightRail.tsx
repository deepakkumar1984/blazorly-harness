import {memo} from 'react';
import {Box, Text} from 'ink';
import type {SessionSnapshot} from '../../src/api/types';
import {orderedDelegations} from '../lib/commands';
import {formatDuration, formatSpeed, formatTokens} from '../lib/format';

export function ProgressBar({percent, width, tone = 'green'}: {percent: number; width: number; tone?: string}) {
  const clamped = Math.max(0, Math.min(100, percent));
  const filled = Math.round((clamped / 100) * width);
  const color = clamped >= 95 ? 'red' : clamped >= 80 ? 'yellow' : tone;
  return (
    <Text>
      <Text color={color}>{'█'.repeat(filled)}</Text>
      <Text dimColor>{'░'.repeat(Math.max(0, width - filled))}</Text>
      <Text dimColor> {Math.round(clamped)}%</Text>
    </Text>
  );
}

function SectionTitle({label, trailing}: {label: string; trailing?: string}) {
  return (
    <Text bold color="cyan">
      {label}{trailing ? <Text dimColor>  {trailing}</Text> : null}
    </Text>
  );
}

export const RightRail = memo(function RightRail({snapshot}: {snapshot: SessionSnapshot}) {
  const context = snapshot.context;
  const todos = snapshot.todos;
  const completed = todos.filter(todo => todo.status === 'completed').length;
  const delegations = orderedDelegations(snapshot).map(index => snapshot.delegations[index]!);
  const runningAgents = delegations.filter(agent => agent.isInProgress).length;
  const contextWindow =
    context?.contextWindowTokens ?? snapshot.route.modelContextWindowTokens ?? snapshot.route.configuredContextWindowTokens;

  return (
    <Box
      width={35}
      flexShrink={0}
      flexDirection="column"
      borderStyle="single"
      borderTop={false}
      borderBottom={false}
      borderRight={false}
      borderColor="gray"
      marginLeft={1}
      paddingLeft={1}
      overflow="hidden"
    >
      <SectionTitle label="CONTEXT" />
      {context ? (
        <>
          <ProgressBar percent={context.occupancyPercent} width={14} />
          <Text dimColor>
            {formatTokens(context.pressureTokens)} / {formatTokens(contextWindow)} tokens
          </Text>
          <Text dimColor>
            {snapshot.stats.completed}/{snapshot.stats.turns} turns
            {snapshot.speed?.averageTokensPerSecond ? `  ·  ${formatSpeed(snapshot.speed.averageTokensPerSecond)} tok/s` : `  ·  ${formatDuration(snapshot.stats.conversationMs)}`}
          </Text>
        </>
      ) : (
        <Text dimColor>No context reading yet.</Text>
      )}
      {snapshot.activeGoal ? (
        <>
          <Text> </Text>
          <SectionTitle label="GOAL" />
          <Text dimColor wrap="wrap">round {snapshot.activeGoal.roundsStarted}/{snapshot.activeGoal.maxRounds}  {snapshot.activeGoal.objective}</Text>
        </>
      ) : null}

      <Text> </Text>
      <SectionTitle label="TASKS" trailing={todos.length > 0 ? `${completed}/${todos.length}` : undefined} />
      {todos.length === 0 ? (
        <Text dimColor>No tasks yet.</Text>
      ) : (
        <>
          <ProgressBar percent={(completed * 100) / todos.length} width={14} />
          {[...todos.filter(todo => todo.status === 'in_progress'), ...todos.filter(todo => todo.status !== 'in_progress' && todo.status !== 'completed'), ...todos.filter(todo => todo.status === 'completed')]
            .slice(0, 7)
            .map((todo, index) => {
              const marker = todo.status === 'in_progress' ? '●' : todo.status === 'completed' ? '✓' : '○';
              const color = todo.status === 'in_progress' ? 'cyan' : todo.status === 'completed' ? 'green' : undefined;
              return (
                <Text key={index} dimColor={todo.status === 'completed'} wrap="wrap">
                  <Text color={color}>{marker} </Text>
                  {todo.content}
                </Text>
              );
            })}
          {todos.length > 7 ? <Text dimColor>… {todos.length - 7} more · /tasks</Text> : null}
        </>
      )}

      <Text> </Text>
      <SectionTitle label="AGENTS" trailing={delegations.length > 0 ? `${runningAgents} running/${delegations.length}` : undefined} />
      {delegations.length === 0 ? (
        <Text dimColor>No delegated agents.</Text>
      ) : (
        <>
          {delegations.slice(0, 4).map(agent => {
            const marker = agent.isInProgress ? '●' : agent.status === 'error' ? '✗' : agent.status === 'aborted' ? '■' : '✓';
            const color = agent.isInProgress ? 'yellow' : agent.status === 'error' ? 'red' : agent.status === 'aborted' ? undefined : 'green';
            return (
              <Box key={agent.childSessionId} flexDirection="column">
                <Text wrap="wrap">
                  <Text color={color}>{marker} </Text>
                  {agent.description || 'delegated agent'}
                </Text>
                <Text dimColor wrap="truncate-end">
                  {agent.isInProgress && agent.activity ? agent.activity : agent.status}
                </Text>
              </Box>
            );
          })}
          {delegations.length > 4 ? <Text dimColor>… {delegations.length - 4} more · /agents</Text> : null}
        </>
      )}
      <Text> </Text>
      <Text dimColor>PgUp/PgDn scroll  ·  /help keys</Text>
    </Box>
  );
});
