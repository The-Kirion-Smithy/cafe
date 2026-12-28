import {useRef,type KeyboardEvent,type ReactNode} from 'react';

export interface WorkspaceTab {
  id: string;
  label: string;
  badge?: string | number;
  content: ReactNode;
  keepMounted?: boolean;
}

/**
 * Single-row horizontally scrollable workspace tabs following Modern Web Guidance:
 * - role="tablist" + button[role="tab"][type="button"] with aria-selected
 * - Non-color underline indicator via CSS ::after border
 * - Left/Right/Home/End keyboard navigation + nearest scrollIntoView
 * - role="tabpanel" with hidden attribute on inactive panels
 */
export function WorkspaceTabs({
  label,
  tabs,
  activeId,
  onSelect,
  idPrefix,
}: {
  label: string;
  tabs: WorkspaceTab[];
  activeId: string;
  onSelect: (id: string) => void;
  idPrefix: string;
}) {
  const listRef = useRef<HTMLDivElement>(null);
  const current = tabs.some(t => t.id === activeId) ? activeId : (tabs[0]?.id ?? '');

  function selectTab(nextId: string, focusButton = false) {
    onSelect(nextId);
    if (listRef.current) {
      const btn = listRef.current.querySelector<HTMLButtonElement>(`button[data-tab-id="${nextId}"]`);
      if (btn) {
        if (focusButton) btn.focus();
        btn.scrollIntoView({block: 'nearest', inline: 'nearest'});
      }
    }
  }

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    const idx = tabs.findIndex(t => t.id === current);
    if (idx < 0) return;
    let next = -1;
    if (e.key === 'ArrowRight') next = (idx + 1) % tabs.length;
    else if (e.key === 'ArrowLeft') next = (idx - 1 + tabs.length) % tabs.length;
    else if (e.key === 'Home') next = 0;
    else if (e.key === 'End') next = tabs.length - 1;
    if (next >= 0) {
      e.preventDefault();
      selectTab(tabs[next].id, true);
    }
  }

  return (
    <div className="ws-tabs">
      <div
        ref={listRef}
        className="ws-tablist"
        role="tablist"
        aria-label={label}
        onKeyDown={onKeyDown}
      >
        {tabs.map(t => {
          const selected = t.id === current;
          return (
            <button
              key={t.id}
              type="button"
              role="tab"
              id={`${idPrefix}-tab-${t.id}`}
              data-tab-id={t.id}
              aria-selected={selected}
              aria-controls={`${idPrefix}-panel-${t.id}`}
              tabIndex={selected ? 0 : -1}
              className="ws-tab"
              onClick={() => selectTab(t.id)}
            >
              <span>{t.label}</span>
              {t.badge !== undefined && t.badge !== '' && t.badge !== 0 && (
                <span className="ws-tab-badge">{t.badge}</span>
              )}
            </button>
          );
        })}
      </div>
      {tabs.map(t => {
        const selected = t.id === current;
        return (
          <div
            key={t.id}
            role="tabpanel"
            id={`${idPrefix}-panel-${t.id}`}
            aria-labelledby={`${idPrefix}-tab-${t.id}`}
            hidden={!selected}
            className="ws-tabpanel"
          >
            {(selected || t.keepMounted) && <div className="ws-tabpanel-inner">{t.content}</div>}
          </div>
        );
      })}
    </div>
  );
}
