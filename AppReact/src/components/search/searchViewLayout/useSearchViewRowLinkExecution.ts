import { useCallback, useMemo } from "react";
import { useDispatch } from "react-redux";
import { useTabNavigation } from "../../../redux/hooks/useTabNavigation";
import { preserveTabInitialPath, getCurrentActiveTab } from "../../../redux/features/ui/navigation/tabnavSlice";
import { isTransactionFormGroupPath } from "../../../helper/navigationHelper";
import { buildLinkTargetTabTitle, getDictViewColumnValue } from "../../../utils/linkTargetTabTitle";
import {
  buildFormGroupOpenPayload,
  cacheFormGroupSession,
  EmAppLinkTargetActionType,
  expandBusinessTemplateForFormGroupOpen,
  filterRowContextMenuFormLinkTargets,
  filterRowContextMenuLinkedSearches,
  shouldOpenAsFormGroup,
} from "../../../utils/transactionFormGroupHelper";
import { appTransactionService } from "../../../webapi/apptransactionsvc";
import { tryExecuteSearchRowDeleteLinkTarget } from "./searchViewRowLinkTargetHelpers";

const EmAppLinkTargetUsageType = {
  SearchViewLinkSystemDefinedPage: 5,
};

/** Row context actions for DayPilot event/task clicks (parity with CalendarViewLayout). */
export function useSearchViewRowLinkExecution(
  viewDto: any,
  viewDataList: any[] = [],
  dataModel?: any,
  onExecuteSearch?: () => Promise<void> | void,
) {
  const dispatch = useDispatch();
  const { addTabAndNavigate } = useTabNavigation();

  const eventMenuLinkTargets = useMemo(() => {
    const list = filterRowContextMenuFormLinkTargets(viewDto?.AppFormLinkTargetList);
    const actionTypeOf = (lt: any) => Number(lt?.ActionType);
    const nonDelete = list.filter((lt: any) => {
      const a = actionTypeOf(lt);
      return (
        a === EmAppLinkTargetActionType.Edit ||
        a === EmAppLinkTargetActionType.EditOnPopup ||
        a === EmAppLinkTargetActionType.Preview ||
        a === EmAppLinkTargetActionType.CreateFromExistingItem
      );
    });
    const deleteLt = list.find((lt: any) => actionTypeOf(lt) === EmAppLinkTargetActionType.Delete) || null;
    // Event menus have no separate trash icon — always include Delete in the menu when configured.
    return deleteLt ? [...nonDelete, deleteLt] : nonDelete;
  }, [viewDto?.AppFormLinkTargetList]);

  const linkedSearchList = useMemo(() => {
    const raw = viewDto?.AppViewLinkedSeaechOrUrlDtoList?.filter((ls: any) => ls?.LinkTargetSearchId) || [];
    return filterRowContextMenuLinkedSearches(raw);
  }, [viewDto?.AppViewLinkedSeaechOrUrlDtoList]);

  const hasFormLinkTargets = Array.isArray(viewDto?.AppFormLinkTargetList) && viewDto.AppFormLinkTargetList.length > 0;

  const isLinkTargetAllowed = useCallback((linkTarget: any, row: any): boolean => {
    if (!linkTarget?.SourceConditionViewColumnId) return true;
    const v = row?.DictViewColumnIDKeyValue?.[linkTarget.SourceConditionViewColumnId];
    return Boolean(v && v !== "False" && v !== "0");
  }, []);

  const executeLinkTarget = useCallback(
    async (linkTarget: any, row: any) => {
      if (!linkTarget || !row) return;
      if (!isLinkTargetAllowed(linkTarget, row)) {
        window.alert(`${linkTarget.NavigationActionName || "Action"} is not available for current row.`);
        return;
      }

      if (await tryExecuteSearchRowDeleteLinkTarget(linkTarget, row, { onExecuteSearch })) {
        return;
      }

      if (
        linkTarget.LinkTargetUsageType === EmAppLinkTargetUsageType.SearchViewLinkSystemDefinedPage &&
        linkTarget.LinkTargetUrlOrRouteCode
      ) {
        let paramId: string | null = null;
        let param1: string | null = null;
        let _param2: string | null = null;
        if (linkTarget.SourceViewColumnId1) {
          paramId = getDictViewColumnValue(row.DictViewColumnIDKeyValue, linkTarget.SourceViewColumnId1) ?? null;
        }
        if (linkTarget.SourceViewColumnId2 && linkTarget.TargetColumn2) {
          param1 = getDictViewColumnValue(row.DictViewColumnIDKeyValue, linkTarget.SourceViewColumnId2) ?? null;
        }
        if (linkTarget.SourceViewColumnId3 && linkTarget.TargetColumn3) {
          _param2 = getDictViewColumnValue(row.DictViewColumnIDKeyValue, linkTarget.SourceViewColumnId3) ?? null;
        }
        const tabTitle = buildLinkTargetTabTitle(
          linkTarget.NavigationActionName,
          Boolean(linkTarget.RowDisplayViewColumnId),
          linkTarget.RowDisplayViewColumnId
            ? getDictViewColumnValue(row.DictViewColumnIDKeyValue, linkTarget.RowDisplayViewColumnId)
            : undefined,
          paramId ?? undefined
        );
        let routeCode = String(linkTarget.LinkTargetUrlOrRouteCode);
        if (routeCode.includes("main.")) routeCode = routeCode.replace("main.", "");
        const paramObj: any = {};
        if (paramId) paramObj.id = paramId;
        if (param1) paramObj.param1 = param1;
        if (_param2) paramObj.param2 = _param2;
        addTabAndNavigate(routeCode, tabTitle, paramObj);
        return;
      }

      const useFormGroup =
        dataModel?.forceTransactionFormGroup ||
        shouldOpenAsFormGroup(linkTarget, viewDto) ||
        Boolean(linkTarget.LinkTargetTransactionGroupId);
      if (useFormGroup) {
        const dictDefaults = dataModel?.dictViewColumnIdAndValue_For_LinkTargetParameterDefaultValue || {};
        let effectiveLinkTarget =
          linkTarget ??
          (dataModel?.forceTransactionFormGroup
            ? viewDto?.AppFormLinkTargetList?.find(
                (lt: any) => lt?.ActionType === EmAppLinkTargetActionType.Edit,
              )
            : null);
        if (!effectiveLinkTarget) {
          window.alert('No form group link target is configured for this view.');
          return;
        }
        let effectiveViewDto = viewDto;
        try {
          const expanded = await expandBusinessTemplateForFormGroupOpen(
            effectiveLinkTarget,
            viewDto,
            (id) => appTransactionService.retrieveOneAppBusinessTemplateGroupExDto(id),
          );
          effectiveLinkTarget = expanded.linkTarget;
          effectiveViewDto = expanded.viewDto;
        } catch (err) {
          console.error('Failed to expand business template before open', err);
        }
        const { tabTitle, sessionKey, param2, sessionData } = buildFormGroupOpenPayload(
          effectiveLinkTarget,
          row,
          effectiveViewDto,
          viewDataList,
          dictDefaults,
          dataModel?.searchid ?? dataModel?.searchDto?.Id ?? null,
        );
        cacheFormGroupSession(dispatch, sessionKey, sessionData);
        const activeTab = getCurrentActiveTab();
        if (activeTab?.tabKey && activeTab.path && !isTransactionFormGroupPath(activeTab.path)) {
          dispatch(preserveTabInitialPath({ tabKey: activeTab.tabKey, path: activeTab.path }));
        }
        addTabAndNavigate('TransactionFormGroup', tabTitle, {
          id: sessionKey,
          preserveLinkTabTitle: true,
          param2,
        });
        return;
      }

      if (linkTarget.LinkTargetTransactionId) {
        let paramId: string | null = null;
        let param1: string | null = null;
        if (linkTarget.SourceViewColumnId1) {
          paramId = getDictViewColumnValue(row.DictViewColumnIDKeyValue, linkTarget.SourceViewColumnId1) ?? null;
        }
        if (linkTarget.SourceViewColumnId2 && linkTarget.TargetColumn2) {
          param1 = getDictViewColumnValue(row.DictViewColumnIDKeyValue, linkTarget.SourceViewColumnId2) ?? null;
        }
        const tabTitle = buildLinkTargetTabTitle(
          linkTarget.NavigationActionName,
          Boolean(linkTarget.RowDisplayViewColumnId),
          linkTarget.RowDisplayViewColumnId
            ? getDictViewColumnValue(row.DictViewColumnIDKeyValue, linkTarget.RowDisplayViewColumnId)
            : undefined,
          paramId ?? undefined
        );
        const paramObj: any = { preserveLinkTabTitle: true };
        if (linkTarget.LinkTargetTransactionId) paramObj.id = linkTarget.LinkTargetTransactionId;
        if (paramId) paramObj.param1 = paramId;
        const param2Payload: Record<string, unknown> = {};
        if (linkTarget.LinkTargetTransactionGroupId) {
          param2Payload.transGroupId = linkTarget.LinkTargetTransactionGroupId;
          param2Payload.LinkTargetTransactionGroupId = linkTarget.LinkTargetTransactionGroupId;
        }
        if (param1) param2Payload.legacyParam1 = param1;
        if (Object.keys(param2Payload).length > 0) {
          paramObj.param2 = param2Payload;
        }
        addTabAndNavigate("FormMasterDetail", tabTitle, paramObj);
      }
    },
    [addTabAndNavigate, dispatch, dataModel, isLinkTargetAllowed, onExecuteSearch, viewDataList, viewDto],
  );

  return {
    eventMenuLinkTargets,
    linkedSearchList,
    hasFormLinkTargets,
    isLinkTargetAllowed,
    executeLinkTarget,
    addTabAndNavigate,
  };
}
