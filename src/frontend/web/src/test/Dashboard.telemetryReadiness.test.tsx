import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { expect, it, vi } from 'vitest';
import { Dashboard } from '@/pages/Dashboard';

vi.mock('@/features/dashboard', () => ({
  useSystemHealth: () => ({
    data: {
      runtime: { status: 'healthy' },
      channels: { status: 'not_configured' },
      workspace: { status: 'unhealthy' },
      lifecycle: { status: 'core_not_ready', readinessReason: 'telemetry_intake_unavailable' },
      actionHints: ['Check the Observability collector and its telemetry route.'],
    },
  }),
  useApplianceHealth: () => ({}),
  ApplianceHealthCard: () => null,
}));
vi.mock('@/features/chat', () => ({ createSession: vi.fn(), useRecentSessions: () => ({}) }));
vi.mock('@/features/settings', () => ({ useAgents: () => ({}) }));
vi.mock('@/features/autopilot', () => ({ useAutopilotSchedules: () => ({}), useAutopilotRuns: () => ({}) }));

it('shows the trace intake failure and directs the owner to the collector', () => {
  render(<MemoryRouter><Dashboard /></MemoryRouter>);

  expect(screen.getByText('Telemetry intake unavailable')).toBeInTheDocument();
  expect(screen.getByText('The appliance could not confirm trace intake.')).toBeInTheDocument();
  expect(screen.getByText(/Check the Observability collector/)).toBeInTheDocument();
  expect(screen.queryByText('Core Not Ready')).not.toBeInTheDocument();
});
