import React from 'react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Checkbox } from '@/components/ui/checkbox';
import { Label } from '@/components/ui/label';
import { Select } from '@/components/ui/select';

export const ObservabilitySection: React.FC<{
  captureMessageContent: boolean;
  logLevel: string;
  savedLogLevel: string;
  saving?: boolean;
  showSaveAction?: boolean;
  onCaptureMessageContentChange(value: boolean): void;
  onLogLevelChange(value: string): void;
  onSave?(): void;
}> = ({
  captureMessageContent,
  logLevel,
  savedLogLevel,
  saving = false,
  showSaveAction = true,
  onCaptureMessageContentChange,
  onLogLevelChange,
  onSave,
}) => (
  <Card className="card-solid">
    <CardHeader>
      <CardTitle>Observability</CardTitle>
      <CardDescription>
        Control what telemetry data is emitted to diagnostic backends.
      </CardDescription>
    </CardHeader>
    <CardContent className="space-y-4">
      <div className="rounded-lg border border-border/80 p-3">
        <div className="flex items-start gap-3">
          <Checkbox
            id="capture-raw-telemetry"
            checked={captureMessageContent}
            onChange={(e) => onCaptureMessageContentChange(e.target.checked)}
          />
          <div className="space-y-1">
            <Label htmlFor="capture-raw-telemetry" className="font-medium">Include raw messages, tool arguments, and tool results in traces</Label>
            <p className="text-xs font-semibold text-destructive">
              This records full prompts and model outputs in traces and full failure messages in Gateway logs and traces.
              These can include file contents, credentials, and personal data. Enable only for short troubleshooting windows.
            </p>
            <p className="text-xs text-muted-foreground">Applies to the next reply after saving.</p>
          </div>
        </div>
      </div>

      <div className="space-y-2">
        <Label htmlFor="system-log-level">Gateway minimum log level</Label>
        <Select
          id="system-log-level"
          value={logLevel}
          onChange={(e) => onLogLevelChange(String(e.target.value || 'DEBUG').toUpperCase())}
        >
          <option value="DEBUG">DEBUG</option>
          <option value="INFO">INFO</option>
          <option value="WARNING">WARNING</option>
          <option value="ERROR">ERROR</option>
          <option value="CRITICAL">CRITICAL</option>
          <option value="NOTSET">Use default (DEBUG)</option>
        </Select>
        <p className="text-xs text-muted-foreground">
          Increase to DEBUG when diagnosing startup and runtime orchestration behavior.
        </p>
      </div>

      <div className="grid grid-cols-1 gap-3 text-sm text-muted-foreground md:grid-cols-2">
        <div>
          <p className="font-medium text-foreground">Raw Message Capture</p>
          <p>{captureMessageContent ? 'enabled' : 'disabled'}</p>
        </div>
        <div>
          <p className="font-medium text-foreground">Saved Gateway Level</p>
          <p>{savedLogLevel === 'NOTSET' ? 'DEBUG (default)' : savedLogLevel}</p>
        </div>
      </div>

      {showSaveAction ? (
        <div className="flex justify-end">
          <Button onClick={onSave} disabled={saving}>
            {saving ? 'Saving...' : 'Save Advanced Settings'}
          </Button>
        </div>
      ) : null}
    </CardContent>
  </Card>
);
