import {Box, Text, useWindowSize} from 'ink';
import type {SessionSnapshot, TodoItem} from '../../src/api/types';
import {orderedDelegations} from '../lib/commands';
import {formatTimeOfDay, shortId} from '../lib/format';
import {ProgressBar} from './RightRail';
import {ScrollView} from './ScrollView';

export function TasksView({snapshot, isActive}: {snapshot: SessionSnapshot; isActive: boolean}) {
  const todos = snapshot.todos;
  const completed = todos.filter(todo => todo.status === 'completed').length;
  const active = todos.filter(todo => todo.status === 'in_progress');
  const pending = todos.filter(todo => todo.status !== 'in_progress' && todo.status !== 'completed');
  const done = todos.filter(todo => todo.status === 'completed');

  return (
    <Box flexGrow={1} flexDirection="column" paddingX={4} paddingY={1}>
      <ScrollView isActive={isActive}>
        <Text bold>Tasks <Text dimColor> {completed}/{todos.length} done</Text></Text>
        <ProgressBar percent={todos.length === 0 ? 0 : (completed * 100) / todos.length} width={30} />
        <Text> </Text>
        {todos.length === 0 ? (
          <>
            <Text dimColor>No tasks in this session yet.</Text>
            <Text dimColor>The model adds tasks through its task tool as work progresses.</Text>
          </>
        ) : (
          <>
            <TaskSection title="IN PROGRESS" items={active} />
            <TaskSection title="PENDING" items={pending} />
            <TaskSection title="COMPLETED" items={done} />
          </>
        )}
      </ScrollView>
    </Box>
  );
}

function TaskSection({title, items}: {title: string; items: TodoItem[]}) {
  if (items.length === 0) return null;
  return (
    <Box flexDirection="column" marginBottom={1}>
      <Text bold color="cyan">{title}</Text>
      {items.map((todo, index) => {
        const marker = todo.status === 'in_progress' ? '●' : todo.status === 'completed' ? '✓' : '○';
        const color = todo.status === 'in_progress' ? 'cyan' : todo.status === 'completed' ? 'green' : undefined;
        return (
          <Text key={index} dimColor={todo.status === 'completed'} wrap="wrap">
            {'  '}<Text color={color}>{marker} </Text>{todo.content}
          </Text>
        );
      })}
    </Box>
  );
}

export function AgentsView({
  snapshot,
  selectedIndex,
  isActive,
}: {
  snapshot: SessionSnapshot;
  selectedIndex: number;
  isActive: boolean;
}) {
  const {rows} = useWindowSize();
  const ordered = orderedDelegations(snapshot).map(index => snapshot.delegations[index]!);
  const selected = ordered.length === 0 ? 0 : Math.max(0, Math.min(selectedIndex, ordered.length - 1));
  const visibleCount = Math.max(1, Math.floor((rows - 10) / 3));
  const start = Math.max(0, Math.min(selected - Math.floor(visibleCount / 2), Math.max(0, ordered.length - visibleCount)));
  const end = Math.min(ordered.length, start + visibleCount);
  const running = ordered.filter(agent => agent.isInProgress).length;

  void isActive;
  return (
    <Box flexGrow={1} flexDirection="column" paddingX={4} paddingY={1} overflow="hidden">
      <Box flexDirection="column">
        <Text bold>
          Agents <Text dimColor> {running} running  ·  {ordered.length} total</Text>
        </Text>
        <Text dimColor>Delegated agents stay inside this session; Enter opens the child session.</Text>
        <Text> </Text>
        {ordered.length === 0 ? (
          <>
            <Text dimColor>No delegated agents in this session.</Text>
            <Text dimColor>Ask the model to delegate parallel work and its children will appear here.</Text>
          </>
        ) : (
          <>
            {start > 0 ? <Text dimColor>↑ {start} earlier agent{start === 1 ? '' : 's'}</Text> : null}
            {ordered.slice(start, end).map((agent, offset) => {
              const index = start + offset;
              const isSelected = index === selected;
              const marker = agent.isInProgress ? '●' : agent.status === 'error' ? '✗' : agent.status === 'aborted' ? '■' : '✓';
              const color = agent.isInProgress ? 'yellow' : agent.status === 'error' ? 'red' : agent.status === 'aborted' ? undefined : 'green';
              const title = `${isSelected ? '›' : ' '} ${marker} ${agent.description || 'delegated agent'}  ·  ${agent.status}`;
              const activity = agent.isInProgress && agent.activity ? agent.activity : agent.summary || 'No activity reported yet.';
              return (
                <Box key={agent.childSessionId} flexDirection="column" marginBottom={0}>
                  {isSelected ? <Text inverse>{title}</Text> : (
                    <Text>
                      {'  '}<Text color={color}>{marker} </Text>
                      <Text bold>{agent.description || 'delegated agent'}</Text>
                      <Text dimColor>  ·  {agent.status}</Text>
                    </Text>
                  )}
                  <Text dimColor wrap="truncate-end">    {activity}</Text>
                  <Text dimColor wrap="truncate-end">
                    {'    '}child {shortId(agent.childSessionId)}  ·  started {formatTimeOfDay(agent.startedAt)}  ·  step {agent.startedSeq}
                  </Text>
                </Box>
              );
            })}
            {end < ordered.length ? <Text dimColor>↓ {ordered.length - end} more agent{ordered.length - end === 1 ? '' : 's'}</Text> : null}
          </>
        )}
      </Box>
    </Box>
  );
}
