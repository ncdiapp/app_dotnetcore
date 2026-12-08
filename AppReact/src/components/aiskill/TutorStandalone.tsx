import React, { useEffect } from 'react';
import AgentChatManagement from './AgentChatManagement';
import { APP_BUILDER_TUTOR_SKILL_KEY } from './AppBuilderTutorPanel';
import { useTheme } from '../../redux/hooks/useTheme';

export const TUTOR_STANDALONE_PATH = '/TutorStandalone';
/** Named browser-tab target: clicking Tutor again focuses this tab instead of opening another. */
export const TUTOR_BROWSER_TAB_NAME = 'appbuilder-tutor-browser-tab';

/**
 * Tutor in its own browser tab.
 * MUST be mounted outside LandingPage: LandingPage restores and saves the shared
 * `tabsState` in localStorage, so a second browser tab running it would overwrite the
 * platform tabs of the first one. This route has no platform tab strip and no tab cache.
 * Supplies its own viewport-height shell (LandingPage normally gives h-screen).
 */
const TutorStandalone: React.FC = () => {
  const { theme, t } = useTheme();

  useEffect(() => {
    const previous = document.title;
    document.title = 'AppBuilder Tutor';
    return () => { document.title = previous; };
  }, []);

  return (
    <div className={`${theme.default} ${t('scrollbar_style')} w-full h-screen flex flex-col overflow-hidden`}>
      <div className={`shrink-0 flex items-center gap-2 px-3 py-1.5 text-xs border-b ${theme.mainContentSection} ${theme.label}`}>
        <i className="fa-solid fa-graduation-cap" aria-hidden="true"></i>
        <span className={`font-semibold ${theme.title}`}>AppBuilder Tutor</span>
        <span className="opacity-75">Keep this browser tab open. Do your building in the other browser tab.</span>
      </div>
      <div className="w-full h-1 flex-auto min-h-0 flex flex-col overflow-hidden">
        <AgentChatManagement
          skillKey={APP_BUILDER_TUTOR_SKILL_KEY}
          routeBasePath={TUTOR_STANDALONE_PATH}
          standalone
        />
      </div>
    </div>
  );
};

export default TutorStandalone;
