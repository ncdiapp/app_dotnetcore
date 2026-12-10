import { getDictViewColumnValue } from '../../../utils/linkTargetTabTitle';
import { EmAppLinkTargetActionType } from '../../../utils/transactionFormGroupHelper';
import { appTransactionService } from '../../../webapi/apptransactionsvc';

function firstValidationErrorMessage(result: any): string | null {
  const vr = result?.ValidationResult;
  if (!vr) return null;
  const hasErrors = vr.HasErrors === true || vr.IsValid === false;
  if (!hasErrors) return null;
  const items = Array.isArray(vr.Items) ? vr.Items : [];
  const err = items.find((i: any) => i?.Message);
  return err?.Message || 'Delete failed.';
}

/** Font Awesome class for a Search row context-menu link target (parity Open vs Delete). */
export function getSearchRowLinkTargetMenuIconClass(linkTarget: any): string | null {
  const configured = String(linkTarget?.IconName || '').trim();
  if (configured) {
    if (configured.includes('fa-')) {
      return configured.includes('fa-solid') || configured.includes('fa ')
        ? configured
        : `fa-solid ${configured}`;
    }
    return `fa-solid ${configured}`;
  }

  const actionType = Number(linkTarget?.ActionType);
  switch (actionType) {
    case EmAppLinkTargetActionType.Delete:
      return 'fa-solid fa-trash';
    case EmAppLinkTargetActionType.Create:
    case EmAppLinkTargetActionType.CreateFromExistingItem:
      return 'fa-solid fa-plus';
    case EmAppLinkTargetActionType.Preview:
      return 'fa-solid fa-eye';
    case EmAppLinkTargetActionType.Edit:
    case EmAppLinkTargetActionType.EditOnPopup:
      return 'fa-solid fa-folder-open';
    default:
      return null;
  }
}

/**
 * Handle Search-view Delete link targets: confirm + DeleteTransactionData + refresh.
 * Returns true when ActionType is Delete (caller must not navigate/open the form).
 */
export async function tryExecuteSearchRowDeleteLinkTarget(
  linkTarget: any,
  row: any,
  options?: { onExecuteSearch?: () => Promise<void> | void },
): Promise<boolean> {
  if (Number(linkTarget?.ActionType) !== EmAppLinkTargetActionType.Delete) {
    return false;
  }

  const transactionId = linkTarget?.LinkTargetTransactionId;
  const pkRaw = linkTarget?.SourceViewColumnId1
    ? getDictViewColumnValue(row?.DictViewColumnIDKeyValue, linkTarget.SourceViewColumnId1)
    : null;
  const rootPrimaryKeyValue =
    pkRaw == null || pkRaw === '' ? null : String(pkRaw);

  if (!transactionId || !rootPrimaryKeyValue) {
    window.alert('Delete is not configured correctly (missing transaction or primary key).');
    return true;
  }

  const actionName = linkTarget?.NavigationActionName || 'Delete';
  if (!window.confirm(`Are you sure you want to delete this record?`)) {
    return true;
  }

  try {
    const result = await appTransactionService.DeleteTransactionData(
      transactionId,
      rootPrimaryKeyValue,
    );
    const errMsg = firstValidationErrorMessage(result);
    if (errMsg) {
      window.alert(errMsg);
      return true;
    }
    if (options?.onExecuteSearch) {
      await options.onExecuteSearch();
    }
  } catch (e) {
    window.alert((e as Error)?.message || `${actionName} failed.`);
  }
  return true;
}
