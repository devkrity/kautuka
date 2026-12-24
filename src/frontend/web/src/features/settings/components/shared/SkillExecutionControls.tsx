import { SegmentedControl } from '@/components/ui/segmented-control';
import { executionContextOptions, skillFileAccessOptions } from './executionContextOptions';

export type ExecutionContext = (typeof executionContextOptions | typeof skillFileAccessOptions)[number]['value'];

interface Props {
  executionContext: ExecutionContext;
  skillName: string;
  onChange: (context: ExecutionContext) => void;
}

export function SkillExecutionControls({ executionContext, skillName, onChange }: Readonly<Props>) {
  return (
    <>
      <div className="text-sm font-medium">Where it runs</div>
      <SegmentedControl
        value={executionContext === 'AgentContext' ? 'AgentContext' : 'OwnContext'}
        onChange={(option) => {
          if ((option === 'AgentContext') !== (executionContext === 'AgentContext'))
            onChange(option);
        }}
        options={executionContextOptions.map((option) => ({ ...option }))}
      />
      {executionContext === 'AgentContext' ? (
        <p>Shares the agent sandbox. Can change or delete files, including chat attachments.</p>
      ) : (
        <div className="space-y-2" role="group" aria-label={skillName + ' · Agent Files'}>
          <div className="text-sm font-medium">Agent Files</div>
          <SegmentedControl
            value={executionContext}
            onChange={(option) => onChange(option)}
            options={skillFileAccessOptions.map((option) => ({ ...option }))}
          />
          {executionContext === 'OwnContextWithEditableAgentFiles' && (
            <p>Can change or delete working files across this agent’s chats. Chat attachments stay read-only.</p>
          )}
        </div>
      )}
    </>
  );
}
