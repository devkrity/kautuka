import React from 'react';
import { Bot, UserRound } from 'lucide-react';

interface TargetItem {
  id: string;
  name: string;
}

interface MemoriesTargetSidebarProps {
  targetList: TargetItem[];
  selectedId: string | null;
  onSelect: (id: string | null) => void;
}

export function MemoriesTargetSidebar({
  targetList,
  selectedId,
  onSelect,
}: MemoriesTargetSidebarProps) {
  return (
    <aside className="workspace-panel-compact">
      <button
        type="button"
        aria-pressed={selectedId === null}
        onClick={() => onSelect(null)}
        className={`workspace-select-item p-2.5 text-sm ${selectedId === null ? 'workspace-select-item-active' : ''}`}
      >
        <span className="inline-flex items-center gap-2 font-medium">
          <UserRound className="h-4 w-4 text-primary" />
          Personal memories
        </span>
      </button>
      <p className="section-label mt-4 mb-2">Helpers</p>

      <div className="workspace-scroll space-y-1">
        {targetList.length === 0 ? (
          <p className="py-4 text-center text-xs text-muted-foreground">No helpers</p>
        ) : (
          targetList.map((item) => (
            <button
              key={item.id}
              type="button"
              aria-pressed={selectedId === item.id}
              onClick={() => onSelect(item.id)}
              className={`workspace-select-item p-2.5 text-sm ${selectedId === item.id ? 'workspace-select-item-active' : ''}`}
            >
              <div className="inline-flex items-center gap-2">
                <Bot className="h-4 w-4 text-primary" />
                <div className="truncate font-medium">{item.name}</div>
              </div>
            </button>
          ))
        )}
      </div>
    </aside>
  );
}
