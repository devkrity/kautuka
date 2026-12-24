import type { ChatMetrics } from '../types/chatTypes';

export const formatTokenCount = (value: number): string => {
  if (!Number.isFinite(value)) return '0';
  const rounded = Math.max(0, Math.round(value));
  return new Intl.NumberFormat('en-US', {
    notation: 'compact',
    maximumFractionDigits: 1,
  }).format(rounded);
};

export const formatElapsed = (elapsedMs: number): string => {
  if (elapsedMs < 1_000) return `${elapsedMs}ms`;
  if (elapsedMs < 60_000) return `${(elapsedMs / 1_000).toFixed(2)}s`;
  const minutes = Math.floor(elapsedMs / 60_000);
  const seconds = Math.floor((elapsedMs % 60_000) / 1_000);
  return `${minutes}.${String(seconds).padStart(2, '0')}`;
};

export const renderMetrics = (metrics?: ChatMetrics): string => {
  if (!metrics) return '';
  return `In ${formatTokenCount(metrics.tokenIn)} · Out ${formatTokenCount(metrics.tokenOut)} · ${formatElapsed(metrics.elapsedMs)}`;
};
