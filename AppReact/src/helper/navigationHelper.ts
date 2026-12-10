/** Strip `?query` so `/agent-chat?skillKey=x` and `/agent-chat` share a route family. */
export function stripPathQuery(path: string): string {
  if (!path) return '';
  const q = path.indexOf('?');
  return q >= 0 ? path.slice(0, q) : path;
}

export function isAgentChatPath(path: string): boolean {
  if (!path) return false;
  const normalized = stripPathQuery(path.startsWith('/') ? path : `/${path}`).toLowerCase();
  return normalized === '/agent-chat';
}

/** `skillKey` from a stored tab path or browser URL (`/agent-chat?skillKey=...`). */
export function getAgentChatSkillKey(path: string): string {
  if (!path) return '';
  const q = path.indexOf('?');
  if (q < 0) return '';
  try {
    return new URLSearchParams(path.slice(q + 1)).get('skillKey') ?? '';
  } catch {
    return '';
  }
}

/** Extract route base path (strip encoded JSON param segment). */
export function extractRouteBasePath(path: string): string {
  if (!path) return '/';
  path = stripPathQuery(path);
  const parts = path.split('/').filter((p) => p);
  if (parts.length === 0) return '/';
  const lastPart = parts[parts.length - 1];
  if (lastPart?.startsWith('%')) {
    return `/${parts.slice(0, -1).join('/')}`;
  }
  try {
    JSON.parse(lastPart);
    return `/${parts.slice(0, -1).join('/')}`;
  } catch {
    return `/${parts.join('/')}`;
  }
}

/** Path updates are only allowed within the same route family (prevents Search/Home path corruption). */
export function canUpdateTabPath(currentPath: string, newPath: string): boolean {
  if (!newPath) return false;
  if (!currentPath) return true;
  if (currentPath === newPath) return true;
  if (isAgentChatPath(currentPath) || isAgentChatPath(newPath)) {
    if (!isAgentChatPath(currentPath) || !isAgentChatPath(newPath)) return false;
    const currentSkill = getAgentChatSkillKey(currentPath);
    const nextSkill = getAgentChatSkillKey(newPath);
    return !currentSkill || !nextSkill || currentSkill === nextSkill;
  }
  if (
    extractRouteBasePath(currentPath).toLowerCase() === extractRouteBasePath(newPath).toLowerCase()
  ) {
    return true;
  }
  // Editor create route `/openapi-doc-editor` becomes `/openapi-doc-editor/{id}` after the first save.
  const current = stripPathQuery(currentPath);
  const next = stripPathQuery(newPath);
  const longer = current.length >= next.length ? current : next;
  const shorter = current.length >= next.length ? next : current;
  if (!longer.startsWith(`${shorter}/`)) return false;
  const extra = longer.slice(shorter.length + 1);
  return extra.length > 0 && !extra.includes('/');
}

/** Parse encoded JSON route param from FormMasterDetail-style paths. */
export function extractJsonRouteParams(path: string): Record<string, unknown> | null {
  if (!path) return null;
  try {
    const parts = stripPathQuery(path).split('/').filter((p) => p);
    const lastPart = parts[parts.length - 1];
    if (!lastPart) return null;
    const json = lastPart.startsWith('%') ? decodeURIComponent(lastPart) : lastPart;
    const parsed = JSON.parse(json);
    return parsed && typeof parsed === 'object' ? (parsed as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

function isRealRouteParam1(value: unknown): boolean {
  if (value == null) return false;
  const s = String(value).trim();
  return s !== '' && s !== '0';
}

/** Browser URL already has ROOTPK but tab path is still Create — upgrade tab, never snap back. */
export function shouldUpgradeFormTabPathFromUrl(tabPath: string, urlPath: string): boolean {
  if (!isTransactionFormInstancePath(tabPath) || !isTransactionFormInstancePath(urlPath)) return false;
  if (extractRouteBasePath(tabPath).toLowerCase() !== extractRouteBasePath(urlPath).toLowerCase()) {
    return false;
  }
  const tabParams = extractJsonRouteParams(tabPath);
  const urlParams = extractJsonRouteParams(urlPath);
  if (!tabParams || !urlParams) return false;
  if (String(tabParams.id ?? '') !== String(urlParams.id ?? '')) return false;
  return isRealRouteParam1(urlParams.param1) && !isRealRouteParam1(tabParams.param1);
}

/** After first Save, rewrite form tab path to include param1 (same shape as Edit open). */
export function buildFormInstancePathWithRootPk(
  existingPathOrBase: string,
  rootPk: string | number,
  paramSeed?: Record<string, unknown> | null,
): string {
  const fromPath = extractJsonRouteParams(existingPathOrBase) || {};
  const seed: Record<string, unknown> = {
    ...fromPath,
    ...(paramSeed || {}),
    param1: String(rootPk).trim(),
  };
  if (seed.isNavigatedFromTab == null) seed.isNavigatedFromTab = true;
  const base = isTransactionFormInstancePath(existingPathOrBase)
    ? extractRouteBasePath(existingPathOrBase)
    : existingPathOrBase.startsWith('/')
      ? existingPathOrBase
      : `/${existingPathOrBase}`;
  return buildRoutePathFromParamObj(base, seed);
}

/** Compare tab stored path with current browser route (handles encoded JSON route params). */
export function tabRoutePathsMatch(tabPath: string, urlPath: string): boolean {
  if (!tabPath || !urlPath) return false;
  if (tabPath === urlPath) return true;
  if (isAgentChatPath(tabPath) || isAgentChatPath(urlPath)) {
    if (!isAgentChatPath(tabPath) || !isAgentChatPath(urlPath)) return false;
    const tabSkill = getAgentChatSkillKey(tabPath);
    const urlSkill = getAgentChatSkillKey(urlPath);
    return !!tabSkill && tabSkill === urlSkill;
  }

  try {
    if (decodeURIComponent(tabPath) === decodeURIComponent(urlPath)) return true;
  } catch {
    // ignore decode errors
  }

  const tabBase = extractRouteBasePath(tabPath);
  const urlBase = extractRouteBasePath(urlPath);
  if (tabBase !== urlBase || tabBase === '/') return false;

  const extractParams = (path: string): Record<string, unknown> | null => {
    try {
      const parts = path.split('/').filter((p) => p);
      const lastPart = parts[parts.length - 1];
      if (!lastPart) return null;
      const json = lastPart.startsWith('%') ? decodeURIComponent(lastPart) : lastPart;
      return JSON.parse(json);
    } catch {
      return null;
    }
  };

  const tabParams = extractParams(tabPath);
  const urlParams = extractParams(urlPath);
  if (tabParams && urlParams) {
    const tabFiltered = { ...tabParams };
    const urlFiltered = { ...urlParams };
    delete tabFiltered.isNavigatedFromTab;
    delete urlFiltered.isNavigatedFromTab;
    const tabKeys = Object.keys(tabFiltered).sort();
    const urlKeys = Object.keys(urlFiltered).sort();
    if (tabKeys.length === urlKeys.length) {
      return tabKeys.every((key) => tabFiltered[key] === urlFiltered[key]);
    }
    return false;
  }

  return false;
}

type TabPathInfo = { tabKey: string; path: string; initialPath?: string };

function repairTabStoredPath(tab: TabPathInfo): string {
  if (tab.tabKey === 'home-tab') {
    const initial = tab.initialPath || tab.path;
    if (isTransactionFormGroupPath(tab.path) && !isTransactionFormGroupPath(initial)) {
      return initial;
    }
    return tab.path || initial || '/home';
  }
  const initial = tab.initialPath || tab.path;
  if (isTransactionFormGroupPath(tab.path) && !isTransactionFormGroupPath(initial)) {
    return initial;
  }
  return tab.path;
}

/** Resolve navigation path for a tab (repairs corrupted Search/Home paths). */
export function resolveTabNavigationPath(tab: TabPathInfo): string {
  return repairTabStoredPath(tab);
}

const TRANSACTION_FORM_GROUP_BASE = '/TransactionFormGroup';
const TRANSACTION_FOLDER_NAVIGATION_BASE = '/transaction-folder-navigation';

export function isTransactionFormGroupPath(path: string): boolean {
  if (!path) return false;
  const normalized = path.startsWith('/') ? path : `/${path}`;
  return (
    normalized === TRANSACTION_FORM_GROUP_BASE ||
    normalized.startsWith(`${TRANSACTION_FORM_GROUP_BASE}/`)
  );
}

/** Each host transaction (Style vs Fabric, etc.) needs its own tab — do not reuse by base path only. */
export function isTransactionFolderNavigationPath(path: string): boolean {
  if (!path) return false;
  const normalized = path.startsWith('/') ? path : `/${path}`;
  return (
    normalized === TRANSACTION_FOLDER_NAVIGATION_BASE ||
    normalized.startsWith(`${TRANSACTION_FOLDER_NAVIGATION_BASE}/`)
  );
}

/**
 * Master-detail / list-edit forms: many different transactions share the same route
 * (e.g. QC Order and QC Garment both use /FormMasterDetail). Reusing by base path
 * would replace the current tab instead of opening a new one.
 */
export function isTransactionFormInstancePath(path: string): boolean {
  if (!path) return false;
  const normalized = (path.startsWith('/') ? path : `/${path}`).toLowerCase();
  const base = extractRouteBasePath(normalized).toLowerCase();
  return (
    base === '/formmasterdetail' ||
    base === '/form-master-detail' ||
    base === '/formlistedit' ||
    base === '/form-list-edit'
  );
}

/**
 * Routes mounted outside LandingPage (no tab chrome). TabNavigationProvider must NOT
 * sync the URL to the active tab on these paths — otherwise a new print/standalone
 * window is immediately redirected to /home (initial active tab).
 */
export function isStandaloneShellPath(path: string): boolean {
  if (!path) return false;
  const normalized = (path.startsWith('/') ? path : `/${path}`).toLowerCase();
  const base = extractRouteBasePath(normalized).toLowerCase();
  return (
    base === '/formmasterdetailprint' ||
    base === '/formmasterdetailstandalone' ||
    base === '/searcheditorstandalone' ||
    base === '/tutorstandalone' ||
    base === '/mcp-authorize' ||
    base === '/login'
  );
}

export const buildRoutePathFromParamObj = (baseRoutePath: string, paramObj: any) => {

    // Convert to JSON string and encode for URL
    const jsonParam = encodeURIComponent(JSON.stringify(paramObj));
    
    // Ensure path starts with / for absolute navigation
    if (!baseRoutePath.startsWith("/")) {
        baseRoutePath = "/" + baseRoutePath;
    }
    
    // Ensure path ends with / before adding param
    if (!baseRoutePath.endsWith("/")) {
        baseRoutePath += "/";
    }

    return `${baseRoutePath}${jsonParam}`;
}

/**
 * Map API RouteCode (e.g. from AppListMenu) to React route path.
 * Ensures menu items and links that open FormListEdit navigate to form-list-edit.
 */
export function getReactPathForRouteCode(routeCode: string): string {
  const code = (routeCode || '').trim();
  if (code === 'FormListEdit') return 'form-list-edit';
  if (code === 'WorkflowExecutionMonitor' || code === 'main.WorkflowExecutionMonitor') {
    return 'workflow-execution-monitor';
  }
  if (code === 'WorkflowAutomationEditor' || code === 'main.WorkflowAutomationEditor') {
    return 'workflow-automation-editor';
  }
  return code;
}

/** Build param object for internal route from routeCode + link (matches useTabNavigation / list menu). */
export function buildParamObjFromRouteCodeAndLink(routeCode: string, linkParam: string): Record<string, any> {
  const routeLower = (routeCode || '').toLowerCase();

  if (routeLower === 'masterdatamanagement') {
    return { searchId: linkParam || null };
  }
  if (routeLower === 'user-editor') {
    return { userId: linkParam || null };
  }
  if (routeLower === 'file-management') {
    const categoryId = linkParam != null && linkParam !== '' ? Number(linkParam) : 3;
    return { defaultCategoryId: categoryId };
  }

  let paramId: string | null = null;
  let param1: string | null = null;
  let param2: string | null = null;

  if (linkParam && linkParam.indexOf('_') > 0) {
    const parts = linkParam.split('_');
    paramId = parts[0] || null;
    param1 = parts[1] || null;
    param2 = parts[2] || null;
  } else {
    paramId = linkParam || null;
  }

  const paramObj: Record<string, any> = { id: paramId };
  if (param1) paramObj.param1 = param1;
  if (param2) paramObj.param2 = param2;
  return paramObj;
}

