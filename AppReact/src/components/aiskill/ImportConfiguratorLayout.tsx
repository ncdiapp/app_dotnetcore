/**
 * Wraps an Import Setting page with an optional right Configurator dock
 * when tenant AI is configured. Same resize pattern as ApiProviderConfiguratorLayout.
 */
import React, { useEffect, useRef, useState } from 'react';
import { useSelector } from 'react-redux';
import { RootState } from '../../redux/store';
import { useTheme } from '../../redux/hooks/useTheme';
import ImportConfiguratorDock, { ImportHostContext } from './ImportConfiguratorDock';

const CONFIG_DOCK_DEFAULT = 360;
const CONFIG_DOCK_MIN = 280;
const CONFIG_DOCK_MAX = 1080;

export type ImportConfiguratorLayoutProps = {
  scope: string;
  /** Inherit Configurator chat when navigating list → editor via agent. */
  continueChatKey?: string | null;
  banner?: string;
  hostContext: ImportHostContext;
  onReload?: () => void | Promise<void>;
  onOpenPreviewTables?: () => void | Promise<void>;
  isDirty?: boolean;
  onSaveDirty?: () => Promise<boolean>;
  defaultOpen?: boolean;
  children: React.ReactNode;
};

const ImportConfiguratorLayout: React.FC<ImportConfiguratorLayoutProps> = ({
  scope,
  continueChatKey,
  banner,
  hostContext,
  onReload,
  onOpenPreviewTables,
  isDirty,
  onSaveDirty,
  defaultOpen = true,
  children,
}) => {
  const { theme } = useTheme();
  const isAiConfigured = useSelector(
    (s: RootState) =>
      !!(s.userSession?.userContext?.IsAiConfigured ?? (s.userSession?.userContext as any)?.isAiConfigured),
  );
  const [showAgentDock, setShowAgentDock] = useState(defaultOpen);
  const [configDockWidthPx, setConfigDockWidthPx] = useState(CONFIG_DOCK_DEFAULT);
  const contentDockSplitRef = useRef<HTMLDivElement | null>(null);
  const configDockResizeDragRef = useRef(false);

  useEffect(() => {
    const onMove = (e: MouseEvent) => {
      if (!configDockResizeDragRef.current || !contentDockSplitRef.current) return;
      const rect = contentDockSplitRef.current.getBoundingClientRect();
      const next = rect.right - e.clientX;
      const maxDock = Math.max(CONFIG_DOCK_MIN, rect.width - 280);
      setConfigDockWidthPx(Math.min(Math.max(next, CONFIG_DOCK_MIN), Math.min(CONFIG_DOCK_MAX, maxDock)));
    };
    const onUp = () => {
      if (!configDockResizeDragRef.current) return;
      configDockResizeDragRef.current = false;
      document.body.style.cursor = '';
      document.body.style.userSelect = '';
    };
    document.addEventListener('mousemove', onMove);
    document.addEventListener('mouseup', onUp);
    return () => {
      document.removeEventListener('mousemove', onMove);
      document.removeEventListener('mouseup', onUp);
    };
  }, []);

  if (!isAiConfigured) {
    return <>{children}</>;
  }

  return (
    <div ref={contentDockSplitRef} className="w-full h-full flex overflow-hidden">
      <div className="w-1 h-full flex-auto min-w-0 overflow-hidden">{children}</div>
      {showAgentDock ? (
        <>
          <div
            className={`w-[6px] shrink-0 cursor-col-resize border-l border-r self-stretch min-h-0 ${theme.inputBox} ${theme.mainContentSection}`}
            role="separator"
            aria-orientation="vertical"
            aria-label="Resize Configurator"
            title="Drag to resize"
            onMouseDown={(e) => {
              e.preventDefault();
              configDockResizeDragRef.current = true;
              document.body.style.cursor = 'col-resize';
              document.body.style.userSelect = 'none';
            }}
          />
          <div
            className="flex-none h-full overflow-hidden border-l"
            style={{ width: configDockWidthPx, minWidth: CONFIG_DOCK_MIN }}
          >
            <ImportConfiguratorDock
              scope={scope}
              continueChatKey={continueChatKey}
              banner={banner}
              hostContext={hostContext}
              onReload={onReload}
              onOpenPreviewTables={onOpenPreviewTables}
              isDirty={isDirty}
              onSaveDirty={onSaveDirty}
              onHidePanel={() => setShowAgentDock(false)}
            />
          </div>
        </>
      ) : (
        <button
          type="button"
          className={`flex-none w-9 h-full text-xs border-0 border-l outline-none ${theme.mainContentSection} ${theme.inputBox} hover:opacity-80`}
          title="Show Configurator"
          aria-label="Show Configurator"
          onClick={() => setShowAgentDock(true)}
        >
          <i className="fa-solid fa-robot" aria-hidden />
        </button>
      )}
    </div>
  );
};

export default ImportConfiguratorLayout;
