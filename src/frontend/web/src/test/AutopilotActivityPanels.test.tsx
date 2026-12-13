import {
  AutopilotActivityPanels,
  type AutopilotInboxItem,
  type AutopilotSchedule,
} from '@/features/autopilot';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

describe('AutopilotActivityPanels', () => {
  it('owns schedule actions and inbox disclosure/read behavior', async () => {
    const runNow = vi.fn().mockResolvedValue(undefined);
    const markInboxRead = vi.fn().mockResolvedValue(undefined);
    const schedule = {
      id: 'schedule-1',
      targetType: 'agent',
      targetId: 'agent-1',
      cronExpression: '*/5 * * * *',
      mode: 'on',
      schedulePromptContext: 'Check status',
      isPaused: false,
    } as AutopilotSchedule;
    const notification = {
      id: 'notification-1',
      isRead: false,
      payloadJson: JSON.stringify({ summary: 'Finished successfully' }),
    } as AutopilotInboxItem;

    render(
      <AutopilotActivityPanels
        schedules={[schedule]}
        runs={[]}
        inbox={[notification]}
        agents={[{ id: 'agent-1', name: 'Planner' }]}
        setDraft={vi.fn()}
        setEditingScheduleId={vi.fn()}
        setDraftFromSchedule={vi.fn()}
        setShowScheduleForm={vi.fn()}
        pauseSchedule={vi.fn()}
        resumeSchedule={vi.fn()}
        runNow={runNow}
        deleteSchedule={vi.fn()}
        markInboxRead={markInboxRead}
        mutating={false}
      />
    );

    await userEvent.click(screen.getByRole('button', { name: /run now/i }));
    await userEvent.click(screen.getByRole('button', { name: /inbox notifications/i }));
    await userEvent.click(screen.getByRole('button', { name: 'Mark read' }));

    expect(runNow).toHaveBeenCalledWith('schedule-1');
    expect(screen.getByText('Finished successfully')).toBeInTheDocument();
    expect(markInboxRead).toHaveBeenCalledWith('notification-1');
  });
  it('shows a named schedule problem, opens its editor, and hides it after resolution', async () => {
    const schedule = { id: 'schedule-zone', targetType: 'agent', targetId: 'agent-1', cronExpression: '0 9 * * *', timeZoneId: 'bad-zone', mode: 'on', isPaused: false } as AutopilotSchedule;
    const warning = { id: 'warning', isRead: false, status: 'invalid_time_zone', payloadJson: JSON.stringify({ scheduleId: schedule.id, message: 'Its time zone is unrecognised.' }) } as AutopilotInboxItem;
    const setDraftFromSchedule = vi.fn();
    const setEditingScheduleId = vi.fn();
    const setShowScheduleForm = vi.fn();
    const props = { schedules: [schedule], runs: [], inbox: [warning], agents: [{ id: 'agent-1', name: 'Planner' }], setDraft: vi.fn(), setEditingScheduleId, setDraftFromSchedule, setShowScheduleForm, pauseSchedule: vi.fn(), resumeSchedule: vi.fn(), runNow: vi.fn(), deleteSchedule: vi.fn(), markInboxRead: vi.fn(), mutating: false };
    const view = render(<AutopilotActivityPanels {...props} />);
    await userEvent.click(screen.getByRole('button', { name: /inbox notifications/i }));
    expect(screen.getByText('Schedule needs attention: Planner')).toBeInTheDocument();
    expect(screen.queryByText(/Run finished/)).not.toBeInTheDocument();
    expect(screen.getByText(/Daily at 9 am.*bad-zone.*unrecognised/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Edit schedule' }));
    expect(setEditingScheduleId).toHaveBeenCalledWith('schedule-zone');
    expect(setDraftFromSchedule).toHaveBeenCalledWith('schedule-zone');
    expect(setShowScheduleForm).toHaveBeenCalledWith(true);
    view.rerender(<AutopilotActivityPanels {...props} agents={[]} schedules={[{ ...schedule, cronExpression: '17 3 * * 2,5' }]} />);
    const warningCard = screen.getByText('Schedule needs attention: Helper').parentElement!;
    expect(warningCard).toHaveTextContent('Custom timetable');
    expect(warningCard).not.toHaveTextContent('17 3 * * 2,5');
    expect(warningCard).not.toHaveTextContent('agent-1');
    view.rerender(<AutopilotActivityPanels {...props} schedules={[]} />);
    expect(screen.queryByText(/Schedule needs attention/)).not.toBeInTheDocument();
    view.rerender(<AutopilotActivityPanels {...props} inbox={[{ ...warning, status: 'resolved', isRead: true }]} />);
    expect(screen.queryByText('Schedule needs attention: Planner')).not.toBeInTheDocument();
    expect(screen.queryByText('Its time zone is unrecognised.')).not.toBeInTheDocument();
  });

});
