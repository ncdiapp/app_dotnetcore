/**
 * Workflow Create auto-save / PK bootstrap that survives FormMasterDetail remounts.
 * LandingPage remounts the Create form on every App-tab switch; mount-local useRef is not enough.
 * sessionStorage backup survives Fast Refresh / HMR which clears module Maps.
 */

const STORAGE_PREFIX = 'appai:workflowCreatePk:';

const autoSavedTabKeys = new Set<string>();
const rootPkByTabKey = new Map<string, string>();

function isRealRootPk(rootPk: unknown): boolean {
  if (rootPk == null) return false;
  const s = String(rootPk).trim();
  return s !== '' && s !== '0';
}

function readStoredPk(tabKey: string): string | null {
  if (!tabKey || typeof sessionStorage === 'undefined') return null;
  try {
    const raw = sessionStorage.getItem(STORAGE_PREFIX + tabKey);
    return isRealRootPk(raw) ? String(raw).trim() : null;
  } catch {
    return null;
  }
}

function writeStoredPk(tabKey: string, rootPk: string): void {
  if (!tabKey || typeof sessionStorage === 'undefined') return;
  try {
    sessionStorage.setItem(STORAGE_PREFIX + tabKey, rootPk);
  } catch {
    // ignore quota / private mode
  }
}

function removeStoredPk(tabKey: string): void {
  if (!tabKey || typeof sessionStorage === 'undefined') return;
  try {
    sessionStorage.removeItem(STORAGE_PREFIX + tabKey);
  } catch {
    // ignore
  }
}

export function markWorkflowCreateAutoSaved(tabKey: string): void {
  if (!tabKey) return;
  autoSavedTabKeys.add(tabKey);
}

export function wasWorkflowCreateAutoSaved(tabKey: string): boolean {
  if (!tabKey) return false;
  if (autoSavedTabKeys.has(tabKey)) return true;
  return readStoredPk(tabKey) != null;
}

/** Remember the ROOTPKID produced by the first Create auto-save for this App tab. */
export function rememberWorkflowCreateRootPk(tabKey: string, rootPk: unknown): void {
  if (!tabKey || !isRealRootPk(rootPk)) return;
  const pk = String(rootPk).trim();
  rootPkByTabKey.set(tabKey, pk);
  autoSavedTabKeys.add(tabKey);
  writeStoredPk(tabKey, pk);
}

export function getRememberedWorkflowCreateRootPk(tabKey: string): string | null {
  if (!tabKey) return null;
  const mem = rootPkByTabKey.get(tabKey);
  if (isRealRootPk(mem)) return String(mem).trim();
  const stored = readStoredPk(tabKey);
  if (stored) {
    rootPkByTabKey.set(tabKey, stored);
    autoSavedTabKeys.add(tabKey);
    return stored;
  }
  return null;
}

/** Prefer cache / form payload PK, then remembered bootstrap PK. */
export function extractRootPkFromFormCachePayload(cached: any): string | null {
  if (!cached || typeof cached !== 'object') return null;
  const candidates = [
    cached?.controllerModel?.rootPrimaryKeyValue,
    cached?.dataModel?.currentFormData?.RootPrimaryKeyValue,
    cached?.dataModel?.rootIdInCache,
    cached?.dataModel?.currentFormData?.DictOneToOneFields?.WorkflowAutomationId,
  ];
  for (const c of candidates) {
    if (isRealRootPk(c)) return String(c).trim();
  }
  return null;
}

/** Drop bootstrap state for closed tabs so a later Create can auto-save again. */
export function pruneWorkflowCreateBootstrap(openTabKeys: Iterable<string>): void {
  const open = new Set(Array.from(openTabKeys).filter(Boolean));
  Array.from(autoSavedTabKeys).forEach((key) => {
    if (!open.has(key)) {
      autoSavedTabKeys.delete(key);
      rootPkByTabKey.delete(key);
      removeStoredPk(key);
    }
  });
  Array.from(rootPkByTabKey.keys()).forEach((key) => {
    if (!open.has(key)) {
      rootPkByTabKey.delete(key);
      removeStoredPk(key);
    }
  });
}

export function isEmptyFormRootPk(rootPk: unknown): boolean {
  return !isRealRootPk(rootPk);
}

/**
 * Resolve ROOTPK from SaveTransactionData response.
 * Prefer RootPrimaryKeyValue; fall back to root unit IsPrimaryKey fields in DictOneToOneFields
 * (API / some DB saves return PK only in field values).
 */
export function extractRootPkFromSavedFormData(
  saved: any,
  transactionDto?: any,
): string | null {
  if (!saved || typeof saved !== 'object') return null;
  const direct = [
    saved.RootPrimaryKeyValue,
    saved.rootPrimaryKeyValue,
    saved.DataTransferFromMasterDetailDto?.RootPrimaryKeyValue,
    saved.DataTransferFromMasterDetailDto?.rootPrimaryKeyValue,
  ];
  for (const c of direct) {
    if (isRealRootPk(c)) return String(c).trim();
  }
  const dict = saved.DictOneToOneFields || {};
  const fields =
    transactionDto?.RootMasterUnit?.AppTransactionFieldList ||
    transactionDto?.AppTransactionUnitList?.[0]?.AppTransactionFieldList ||
    [];
  const truthy = (v: any) =>
    v === true || v === 1 || v === '1' || (typeof v === 'string' && v.toLowerCase() === 'true');
  for (const f of fields) {
    if (!truthy(f?.IsPrimaryKey) && !truthy(f?.isPrimaryKey)) continue;
    const name = f?.DataBaseFieldName || f?.dataBaseFieldName;
    if (name != null && isRealRootPk(dict[name])) return String(dict[name]).trim();
  }
  return null;
}
