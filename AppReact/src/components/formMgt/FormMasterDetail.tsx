import React, { useState, useEffect, useRef, useMemo, useCallback } from 'react';
import { createPortal } from 'react-dom';
import { useParams, useNavigate } from 'react-router-dom';
import { useDispatch } from 'react-redux';
import { setIsBusy, setIsNotBusy } from '../../redux/features/ui/feedback/busyLoaderSlice';
import { updateCurrentTabLabel, updateTabLabel, updateActiveTabPath, updateTabPath, getDataModelFromCache, getCurrentActiveTab } from '../../redux/features/ui/navigation/tabnavSlice';
import { store } from '../../redux/store';
import {
  buildFormInstancePathWithRootPk,
  extractJsonRouteParams,
  getReactPathForRouteCode,
  isTransactionFormInstancePath,
} from '../../helper/navigationHelper';
import { useTabDataAutoCache } from '../../redux/hooks/useTabNavigation';
import { useErrorMessage } from '../../redux/hooks/useErrorMessage';
import { useTheme } from '../../redux/hooks/useTheme';
import { appTransactionService } from '../../webapi/apptransactionsvc';
import MasterDetailEditLayoutForm from './FormMasterDetail/MasterDetailEditLayoutForm';
import { dynamicLayoutService } from '../../webapi/dynamiclayoutsvc';
import { EmbeddedLinkedPopupFrame } from './EmbeddedLinkedPopupFrame';
import WorkflowExecutionMonitor from '../workflow/WorkflowExecutionMonitor';
import appHelper from '../../helper/appHelper';
import { applyLinkTargetValueMappingToFormData } from './FormMasterDetail/MasterDetailFlexLayoutForm/FormControls/formDataBindingHelper';
import { buildLinkTargetTabTitle } from '../../utils/linkTargetTabTitle';
import {
  extractRootPkFromFormCachePayload,
  extractRootPkFromSavedFormData,
  getRememberedWorkflowCreateRootPk,
  isEmptyFormRootPk,
  rememberWorkflowCreateRootPk,
} from './FormMasterDetail/workflowCreateTabBootstrap';

/** Prefer a FormMasterDetail tab for this transaction — never Search/Home. */
function resolveFormOwnerTabKey(
  preferredKey: string | null,
  transactionId: number | string | null,
): string | null {
  const tabs = store.getState().tabnav.tabs || [];
  const sameTx = tabs.filter((t) => {
    if (!isTransactionFormInstancePath(t.path)) return false;
    const p = extractJsonRouteParams(t.path);
    return String(p?.id ?? '') === String(transactionId ?? '');
  });
  if (preferredKey && sameTx.some((t) => t.tabKey === preferredKey)) return preferredKey;
  if (sameTx.length === 0) return null;
  const createLike = sameTx.find((t) => isEmptyFormRootPk(extractJsonRouteParams(t.path)?.param1));
  if (createLike) return createLike.tabKey;
  return sameTx.find((t) => t.isActive)?.tabKey ?? sameTx[0]?.tabKey ?? null;
}

/** When provided, form runs in embedded mode (e.g. User Editor "User Detail Info" tab) without route params. */
export type FormMasterDetailEmbeddedProps = {
    embeddedTransactionId: number;
    embeddedRootPrimaryKeyValue: string | number | null;
    embeddedParam2?: Record<string, unknown>;
};

export type FormMasterDetailActionApi = {
    save: () => Promise<void>;
    refresh: () => void;
    reload: () => void;
    /** Template form-group: main toolbar Calculation must run header forms too (Save already did). */
    calculate: () => Promise<void>;
};

export type TemplateHeaderEmbeddedForm = {
    key: string;
    transactionId: number;
    rootPrimaryKeyValue: string | number | null;
    param2?: Record<string, unknown>;
};

export type FormMasterDetailSaveState = {
    isDirty: boolean;
    isNewForm: boolean;
};

/**
 * Stable empty default for `templateHeaderForms`. A `= []` default parameter creates a NEW array
 * on every render; effects/memos that depend on it then re-run every render. The template-header
 * embedded <FormMasterDetail> (rendered without this prop) used to get a fresh [] each render,
 * which made the header-API reset effect loop infinitely (sustained CPU in the form group).
 */
const EMPTY_TEMPLATE_HEADER_FORMS: TemplateHeaderEmbeddedForm[] = [];

type FormMasterDetailProps = {
    embedded?: FormMasterDetailEmbeddedProps | null;
    /** Template form-group header transactions rendered inside TemplateHeaderContainer (menu stays on main). */
    templateHeaderForms?: TemplateHeaderEmbeddedForm[];
    /** Optional: expose Save/Refresh/Reload for a parent toolbar (e.g. My Profile Details tab). */
    onFormActionApiReady?: (api: FormMasterDetailActionApi) => void;
    /** Notify parent when dirty/new state changes (template header forms report to main toolbar). */
    onFormSaveStateChange?: (state: FormMasterDetailSaveState) => void;
    /** After Save succeeds — FormGroup Create uses this to bind ROOTPK into the host session. */
    onAfterSave?: (savedFormData: any) => void;
    /** When set, overrides field-setting buttons visibility (template header forms follow the main toolbar toggle). */
    forceEnableFormConfigButtons?: boolean;
};

type TemplateHeaderEmbeddedFormProps = {
    hdr: TemplateHeaderEmbeddedForm;
    onApiReady: (key: string, api: FormMasterDetailActionApi) => void;
    onApiUnmount: (key: string) => void;
    onSaveStateChange: (key: string, state: FormMasterDetailSaveState) => void;
    forceEnableFormConfigButtons?: boolean;
};

const TemplateHeaderEmbeddedForm: React.FC<TemplateHeaderEmbeddedFormProps> = ({
    hdr,
    onApiReady,
    onApiUnmount,
    onSaveStateChange,
    forceEnableFormConfigButtons,
}) => {
    const handleFormActionApiReady = useCallback(
        (api: FormMasterDetailActionApi) => {
            onApiReady(hdr.key, api);
        },
        [hdr.key, onApiReady],
    );

    const handleFormSaveStateChange = useCallback(
        (state: FormMasterDetailSaveState) => {
            onSaveStateChange(hdr.key, state);
        },
        [hdr.key, onSaveStateChange],
    );

    useEffect(() => () => onApiUnmount(hdr.key), [hdr.key, onApiUnmount]);

    return (
        <FormMasterDetail
            embedded={{
                embeddedTransactionId: hdr.transactionId,
                embeddedRootPrimaryKeyValue: hdr.rootPrimaryKeyValue,
                embeddedParam2: hdr.param2,
            }}
            onFormActionApiReady={handleFormActionApiReady}
            onFormSaveStateChange={handleFormSaveStateChange}
            forceEnableFormConfigButtons={forceEnableFormConfigButtons}
        />
    );
};

const FormMasterDetail: React.FC<FormMasterDetailProps> = ({
    embedded = null,
    templateHeaderForms = EMPTY_TEMPLATE_HEADER_FORMS,
    onFormActionApiReady,
    onFormSaveStateChange,
    onAfterSave,
    forceEnableFormConfigButtons,
}) => {
    const { theme } = useTheme();
    const dispatch = useDispatch();
    const navigate = useNavigate();
    const { showError } = useErrorMessage();

    const { param } = useParams<{ param: string }>();

    const isEmbedded = embedded != null && embedded.embeddedTransactionId != null;

    // Own the App tab that opened this form so post-save path updates still hit Create
    // even if the user already switched to Search (updateActiveTabPath would miss).
    const formOwnerTabKeyRef = useRef<string | null>(
        isEmbedded ? null : (getCurrentActiveTab()?.tabKey ?? null),
    );
    // Sticky PK after Create auto-save — URL/param sync must not wipe it on remount.
    const stickyRootPkRef = useRef<string | null>(null);
    useEffect(() => {
        if (isEmbedded) return;
        if (!formOwnerTabKeyRef.current) {
            formOwnerTabKeyRef.current = getCurrentActiveTab()?.tabKey ?? null;
        }
    }, [isEmbedded]);

    const hydrateParamObjWithRememberedPk = (parsed: any): any => {
        if (!parsed || typeof parsed !== 'object') return parsed;
        if (!isEmptyFormRootPk(parsed.param1)) {
            stickyRootPkRef.current = String(parsed.param1).trim();
            return parsed;
        }
        const tabKey = formOwnerTabKeyRef.current || getCurrentActiveTab()?.tabKey || null;
        const remembered =
            stickyRootPkRef.current ||
            (tabKey ? getRememberedWorkflowCreateRootPk(tabKey) : null);
        if (!remembered) return parsed;
        stickyRootPkRef.current = remembered;
        return { ...parsed, param1: remembered };
    };

    const [paramObj, setParamObj] = useState<any>(() => {
        if (isEmbedded && embedded) {
            return {
                id: embedded.embeddedTransactionId,
                param1: embedded.embeddedRootPrimaryKeyValue ?? undefined,
                param2: embedded.embeddedParam2 ?? {},
            };
        }
        if (param) {
            try {
                const decodedParam = decodeURIComponent(param);
                return hydrateParamObjWithRememberedPk(JSON.parse(decodedParam));
            } catch (error) {
                console.error('Error parsing param JSON:', error);
                return {};
            }
        }
        return {};
    });

    useEffect(() => {
        if (isEmbedded && embedded) {
            setParamObj({
                id: embedded.embeddedTransactionId,
                param1: embedded.embeddedRootPrimaryKeyValue ?? undefined,
                param2: embedded.embeddedParam2 ?? {},
            });
            return;
        }
        if (param) {
            try {
                const decodedParam = decodeURIComponent(param);
                const parsed = hydrateParamObjWithRememberedPk(JSON.parse(decodedParam));
                setParamObj(parsed);
            } catch (error) {
                console.error('Error parsing param JSON:', error);
                showError('Invalid URL parameters. ' + error);
                setParamObj({});
            }
        } else {
            const tabKey = formOwnerTabKeyRef.current || getCurrentActiveTab()?.tabKey || null;
            const remembered =
                stickyRootPkRef.current ||
                (tabKey ? getRememberedWorkflowCreateRootPk(tabKey) : null);
            if (remembered) {
                setParamObj((prev: any) => hydrateParamObjWithRememberedPk({ ...(prev || {}), param1: remembered }));
            } else {
                setParamObj({});
            }
        }
    }, [param, showError, isEmbedded, embedded?.embeddedTransactionId, embedded?.embeddedRootPrimaryKeyValue, embedded?.embeddedParam2]);

    const transactionId = paramObj.id ? Number(paramObj.id) : null;
    const rootPrimaryKeyValue = paramObj.param1 ?? null;

    const param2Obj = useMemo(() => {
        let raw: any = {};
        if (!paramObj.param2) {
            raw = {};
        } else if (typeof paramObj.param2 === 'string') {
            try {
                raw = JSON.parse(paramObj.param2);
            } catch {
                raw = {};
            }
        } else {
            raw = paramObj.param2;
        }
        // Standalone share links may still carry host-context flags from older URL builders.
        // Clear embed/group-only flags so the form loads as a normal top-level page.
        if (raw?.isStandalone) {
            return {
                ...raw,
                isEmbeddedByOtherPage: false,
                isTransactionFormGroup: false,
                isNavigatedFromTab: false,
            };
        }
        return raw;
    }, [paramObj.param2]);

    // Controller model state
    const [controllerModel, setControllerModel] = useState<any>({
        transactionId: transactionId,
        rootPrimaryKeyValue: rootPrimaryKeyValue,
        formRequestMode: rootPrimaryKeyValue ? 'Edit' : 'New',
        uiId: `form_${Date.now()}`,
        // Angular: param2Obj.isEnableFormConfigButtons || false
        isEnableFormConfigButtons: param2Obj?.isEnableFormConfigButtons ?? false,
        isAutoReopenCurrentFormAfterChange: true,
        param2Obj: param2Obj,
        isPreview: param2Obj.isPreview || false,
        isPrint: param2Obj.isPrint || false,
        isConfigTestRun: param2Obj.isPreview || false,
        isFormImportTemplate: param2Obj.isFormImportTemplate || false,
        isFilePropertyEdit: param2Obj.isFilePropertyEdit || false,
        opennedFormAutoExecuteCommandId: param2Obj.opennedFormAutoExecuteCommandId || null,
        isTemplateHeader: param2Obj.isTemplateHeader || false,
        TemplateHeaderName: param2Obj.TemplateHeaderName || '',
        isNeedExecuteDataloadOnOpenNewForm: param2Obj.isNeedExecuteDataloadOnOpenNewForm !== false,
        isNeedPreSaveNewFormData: param2Obj.isNeedPreSaveNewFormData || false,
    });

    const toggleFormConfigButtons = useCallback(() => {
        setControllerModel((prev: any) => ({
            ...prev,
            isEnableFormConfigButtons: !(prev?.isEnableFormConfigButtons ?? false),
        }));
    }, []);

    // Keep controllerModel identity in sync with the live transaction so toolbar actions
    // (Configuration, Edit Workflow, Print, URL Link) target the CURRENTLY selected transaction,
    // not the first one. In a transaction form group the embedded <FormMasterDetail> instance is
    // reused (no key) when switching sidebar items, so transactionId/rootPrimaryKeyValue/param2
    // change via props without a remount — stale param2Obj would otherwise leave a template-header
    // form showing its own FormMainMenus (duplicate MENU BAR with the main form).
    useEffect(() => {
        setControllerModel((prev: any) => {
            const nextIsTemplateHeader = Boolean(param2Obj?.isTemplateHeader);
            const nextIsPreview = Boolean(param2Obj?.isPreview);
            const nextIsPrint = Boolean(param2Obj?.isPrint);
            const nextIsFilePropertyEdit = Boolean(param2Obj?.isFilePropertyEdit);
            const nextTemplateHeaderName = param2Obj?.TemplateHeaderName || '';
            const nextAutoCmd = param2Obj?.opennedFormAutoExecuteCommandId || null;
            const sameIdentity =
                prev?.transactionId === transactionId &&
                prev?.rootPrimaryKeyValue === rootPrimaryKeyValue;
            const sameParam2Role =
                prev?.isTemplateHeader === nextIsTemplateHeader &&
                prev?.isPreview === nextIsPreview &&
                prev?.isPrint === nextIsPrint &&
                prev?.isFilePropertyEdit === nextIsFilePropertyEdit &&
                prev?.TemplateHeaderName === nextTemplateHeaderName &&
                prev?.opennedFormAutoExecuteCommandId === nextAutoCmd &&
                prev?.param2Obj === param2Obj;
            if (sameIdentity && sameParam2Role) {
                return prev;
            }
            return {
                ...prev,
                transactionId,
                rootPrimaryKeyValue,
                formRequestMode: rootPrimaryKeyValue ? 'Edit' : 'New',
                param2Obj,
                isPreview: nextIsPreview,
                isPrint: nextIsPrint,
                isConfigTestRun: nextIsPreview,
                isFormImportTemplate: Boolean(param2Obj?.isFormImportTemplate),
                isFilePropertyEdit: nextIsFilePropertyEdit,
                opennedFormAutoExecuteCommandId: nextAutoCmd,
                isTemplateHeader: nextIsTemplateHeader,
                TemplateHeaderName: nextTemplateHeaderName,
                isNeedExecuteDataloadOnOpenNewForm: param2Obj?.isNeedExecuteDataloadOnOpenNewForm !== false,
                isNeedPreSaveNewFormData: Boolean(param2Obj?.isNeedPreSaveNewFormData),
            };
        });
    }, [transactionId, rootPrimaryKeyValue, param2Obj]);

    // Template header forms follow the main form's "Enable Field Setting Buttons" toggle.
    useEffect(() => {
        if (forceEnableFormConfigButtons === undefined) return;
        setControllerModel((prev: any) => {
            if (prev?.isEnableFormConfigButtons === forceEnableFormConfigButtons) return prev;
            return { ...prev, isEnableFormConfigButtons: forceEnableFormConfigButtons };
        });
    }, [forceEnableFormConfigButtons]);

    // Data model state
    const [dataModel, setDataModel] = useState<any>({
        rootIdInCache: rootPrimaryKeyValue,
        doing_async: false,
        currentFormData: null,
        currentFormStructure: null,
        isTransactionForm: true,
        isHideCilldFormAdvancedMenus: true,
        dictChildTransactionUnitIdDataSource: {},
        dictGrandChildTransactionUnitIdDataSource: {},
        dictFieldEntityDataSource: {},
        dictFieldEntityDataMap: {},
        dictChangedUnitId: {},
        isLoading: false,
    });

    // Form structure data ref (similar to _FormStructureData in AngularJS)
    const formStructureDataRef = useRef<any>(null);

    // Cache for DynamicLayout data (per transactionId)
    // This ensures we only call the API once per transactionId per user session
    const dynamicLayoutCacheRef = useRef<Map<string, any>>(new Map());

    // Store transactionExDto from DynamicLayout (loaded once per transactionId)
    const transactionExDtoRef = useRef<any>(null);

    const lastLoadedKeyRef = useRef<string | null>(null);
    /** First save must not restore the new-form tab cache, or the id and Start Run stay hidden. */
    const skipFormCacheOnceRef = useRef(false);
    /** Bumps on each load so a stale in-flight load cannot leave isLoading stuck true. */
    const loadGenerationRef = useRef(0);
    /** Always invoke the latest loaders (Refresh/Reload must not use a stale closure). */
    const loadDataFromServerRef = useRef<() => Promise<void>>(async () => {});
    const refreshFormDataRef = useRef<() => Promise<void>>(async () => {});
    const [headerReloadNonce, setHeaderReloadNonce] = useState(0);

    const [workflowMonitorPopup, setWorkflowMonitorPopup] = useState<{
        popupZIndex: number;
        workflowTransactionId: number;
        rootPrimaryKeyValue: string | number;
        watchUntilComplete?: boolean;
    } | null>(null);

    const [templateHeaderContainerEl, setTemplateHeaderContainerEl] = useState<HTMLElement | null>(null);
    const headerFormApisRef = useRef<Map<string, FormMasterDetailActionApi>>(new Map());
    const headerSaveStateRef = useRef<Map<string, FormMasterDetailSaveState>>(new Map());
    const [headerApiVersion, setHeaderApiVersion] = useState(0);
    const [headerSaveStateVersion, setHeaderSaveStateVersion] = useState(0);

    const handleTemplateHeaderContainerReady = useCallback((element: HTMLElement | null) => {
        setTemplateHeaderContainerEl(element);
    }, []);

    const registerHeaderFormApi = useCallback((key: string, api: FormMasterDetailActionApi) => {
        headerFormApisRef.current.set(key, api);
        setHeaderApiVersion((v) => v + 1);
    }, []);

    const unregisterHeaderFormApi = useCallback((key: string) => {
        let changed = false;
        if (headerFormApisRef.current.delete(key)) changed = true;
        if (headerSaveStateRef.current.delete(key)) changed = true;
        if (changed) {
            setHeaderApiVersion((v) => v + 1);
            setHeaderSaveStateVersion((v) => v + 1);
        }
    }, []);

    const handleHeaderSaveStateChange = useCallback((key: string, state: FormMasterDetailSaveState) => {
        const prev = headerSaveStateRef.current.get(key);
        if (prev?.isDirty === state.isDirty && prev?.isNewForm === state.isNewForm) return;
        headerSaveStateRef.current.set(key, state);
        setHeaderSaveStateVersion((v) => v + 1);
    }, []);

    useEffect(() => {
        // Only reset (and bump versions) when there is actually cached header state to clear.
        // Bumping versions unconditionally here would re-render the whole form subtree on every
        // change of `templateHeaderForms`, and combined with an unstable [] default it loops.
        if (headerFormApisRef.current.size === 0 && headerSaveStateRef.current.size === 0) return;
        headerFormApisRef.current.clear();
        headerSaveStateRef.current.clear();
        setHeaderApiVersion((v) => v + 1);
        setHeaderSaveStateVersion((v) => v + 1);
    }, [templateHeaderForms]);

    const additionalFormActionApis = useMemo(
        () => Array.from(headerFormApisRef.current.values()),
        [headerApiVersion, templateHeaderForms],
    );

    const additionalFormCanSave = useMemo(() => {
        return Array.from(headerSaveStateRef.current.values()).some(
            (state) => state.isDirty || state.isNewForm,
        );
    }, [headerSaveStateVersion]);

    const additionalFormIsDirty = useMemo(() => {
        return Array.from(headerSaveStateRef.current.values()).some((state) => state.isDirty);
    }, [headerSaveStateVersion]);

    useEffect(() => {
        if (!onFormSaveStateChange) return;
        const isDirty = dataModel.currentFormData?.IsDirty === true;
        const isNewForm =
            dataModel.currentFormData?.IsNew === true ||
            controllerModel?.formRequestMode === 'New' ||
            controllerModel?.rootPrimaryKeyValue == null ||
            String(controllerModel?.rootPrimaryKeyValue ?? '').trim() === '';
        onFormSaveStateChange({ isDirty, isNewForm });
    }, [
        onFormSaveStateChange,
        dataModel.currentFormData?.IsDirty,
        dataModel.currentFormData?.IsNew,
        controllerModel?.formRequestMode,
        controllerModel?.rootPrimaryKeyValue,
    ]);

    const buildFieldEntityMaps = useCallback((formData: any, formStructureData: any, currentDataModel: any) => {
        const dictFieldEntityDataSource = { ...(currentDataModel?.dictFieldEntityDataSource ?? {}) };
        const dictFieldEntityDataMap = { ...(currentDataModel?.dictFieldEntityDataMap ?? {}) };

        const dictEntityDataSource = formStructureData?.DictStandAloneEntityDataSource ?? {};
        const dictFieldIdMappingEntityId = formStructureData?.DictStandAloneFiledIDMappingEntityID ?? {};
        const dictCascadingFieldDataSource = formData?.DictCascadingFiledDataSource ?? {};
        const dictAutoCompleteFieldDataSource = formData?.DictAutoCompleteFieldDataSource ?? {};
        const dictForeignUnitMasterFieldLookup = formData?.DictForeignUnitMasterFieldlIdLookupItem ?? {};

        Object.keys(dictFieldIdMappingEntityId).forEach((fieldId: string) => {
            const entityId = dictFieldIdMappingEntityId[fieldId];
            const standaloneItems = entityId != null ? (dictEntityDataSource?.[entityId] ?? []) : [];
            const itemSource = dictCascadingFieldDataSource?.[fieldId]
                ?? dictAutoCompleteFieldDataSource?.[fieldId]
                ?? standaloneItems
                ?? [];

            dictFieldEntityDataSource[fieldId] = Array.isArray(itemSource) ? itemSource : [];
            dictFieldEntityDataMap[fieldId] = {
                itemsSource: dictFieldEntityDataSource[fieldId],
                valueMember: 'Id',
                displayMember: 'Display',
            };
        });

        Object.keys(dictForeignUnitMasterFieldLookup).forEach((unitId: string) => {
            const dictFieldItems = dictForeignUnitMasterFieldLookup[unitId] ?? {};
            Object.keys(dictFieldItems).forEach((fieldId: string) => {
                const itemSource = dictFieldItems[fieldId] ?? [];
                dictFieldEntityDataSource[fieldId] = Array.isArray(itemSource) ? itemSource : [];
                dictFieldEntityDataMap[fieldId] = {
                    itemsSource: dictFieldEntityDataSource[fieldId],
                    valueMember: 'Id',
                    displayMember: 'Display',
                };
            });
        });

        return { dictFieldEntityDataSource, dictFieldEntityDataMap };
    }, []);

    const reportFormLoadError = useCallback((message: string) => {
        if (param2Obj?.isEmbeddedByOtherPage) {
            appHelper.debugLog('[FormMasterDetail embedded]', message);
            return;
        }
        showError(message);
    }, [param2Obj?.isEmbeddedByOtherPage, showError]);

    // Load dynamic layout from server (cached per transactionId + root PK)
    const loadDynamicLayout = async (): Promise<any> => {
        if (!transactionId) return null;

        const layoutCacheKey = `${transactionId}-${rootPrimaryKeyValue ?? ''}`;
        if (dynamicLayoutCacheRef.current.has(layoutCacheKey)) {
            const cachedData = dynamicLayoutCacheRef.current.get(layoutCacheKey);
            return cachedData;
        }

        try {
            const transGroupId = controllerModel.param2Obj?.transGroupId ?? controllerModel.param2Obj?.LinkTargetTransactionGroupId;
            const transactionExDto = await dynamicLayoutService.getTransactionForm(
                transactionId,
                transGroupId != null && transGroupId !== '' ? Number(transGroupId) : undefined,
                rootPrimaryKeyValue != null ? String(rootPrimaryKeyValue) : undefined,
                controllerModel?.param2Obj?.isPrint ? 'true' : undefined,
                controllerModel.opennedFormAutoExecuteCommandId,
                controllerModel.isPreview ? 'true' : undefined
            );

            dynamicLayoutCacheRef.current.set(layoutCacheKey, transactionExDto);

            return transactionExDto;
        } catch (error) {
            console.error('Error loading dynamic layout:', error);
            reportFormLoadError((error as Error).message);
            return null;
        }
    };

    // Load form structure from server
    const loadFormStructure = async (): Promise<any> => {
        if (!transactionId) return null;

        try {
            const transGroupId = controllerModel.param2Obj?.transGroupId ?? controllerModel.param2Obj?.LinkTargetTransactionGroupId;
            const formStructure = await appTransactionService.getFormStructure(
                transactionId,
                transGroupId != null && transGroupId !== '' ? Number(transGroupId) : undefined,
            );
            formStructureDataRef.current = formStructure;
            setDataModel((prev: any) => ({
                ...prev,
                currentFormStructure: formStructure
            }));
            return formStructure;
        } catch (error) {
            console.error('Error loading form structure:', error);
            reportFormLoadError((error as Error).message);
            return null;
        }
    };

    // Load form data from server.
    // isLoading is owned ONLY by loadDataFromServer / refreshFormData (not here) to avoid
    // concurrent-load races where a stale success clears a newer load's overlay (or vice versa).
    const loadFormData = async (formStructureData: any, loadGeneration?: number) => {
        if (!transactionId || !formStructureData) return;
        const isStale = () =>
            loadGeneration != null && loadGeneration !== loadGenerationRef.current;

        try {
            dispatch(setIsBusy());
            if (!isStale()) {
                setDataModel((prev: any) => ({ ...prev, doing_async: true }));
            }

            const isNew = isEmptyFormRootPk(rootPrimaryKeyValue);

            // Angular parity:
            // - New form uses GetNewFormData (or GetNewFormDataFromDataTransfer when Link Target / DT command preloads)
            // - Edit form uses GetFormData (including IsAutoExecuteOnFormOpen / open command)
            const transGroupId = controllerModel.param2Obj?.transGroupId ?? controllerModel.param2Obj?.LinkTargetTransactionGroupId;
            const dtPreload = param2Obj?.newFormLinkTargetPreLoadSettingObj;
            const dtSettingId = dtPreload?.dataTransferSettingId ?? dtPreload?.DataTransferSettingId;
            const dtSrcRid = dtPreload?.srcTransactionRid ?? dtPreload?.SrcTransactionRid;
            let rawFormData: any;
            if (
                isNew &&
                dtSettingId != null &&
                String(dtSettingId).trim() !== '' &&
                dtSrcRid != null &&
                String(dtSrcRid).trim() !== ''
            ) {
                rawFormData = await appTransactionService.getNewFormDataFromDataTransfer(dtSettingId, dtSrcRid);
            } else if (isNew) {
                rawFormData = await appTransactionService.getNewFormData(transactionId, controllerModel.isConfigTestRun === true);
            } else {
                rawFormData = await appTransactionService.getFormData({
                    transactionId: transactionId,
                    rootPrimaryKeyValue: rootPrimaryKeyValue != null ? String(rootPrimaryKeyValue) : undefined,
                    transGroupId: transGroupId != null && transGroupId !== '' ? Number(transGroupId) : undefined,
                    autoExecuteCommandId: controllerModel.opennedFormAutoExecuteCommandId || null,
                    selectDataRow: param2Obj?.selecedDataRow ?? null,
                });
            }

            if (isStale()) return;

            let formData = {
                ...(rawFormData ?? {}),
                TransactionId: rawFormData?.TransactionId ?? transactionId,
                IsNew: rawFormData?.IsNew ?? isNew,
                IsShowSaveButton: rawFormData?.IsShowSaveButton ?? true,
            };

            const linkTargetValueMapping = param2Obj?.linkTargetValueMapping;
            if (
                isNew &&
                linkTargetValueMapping &&
                typeof linkTargetValueMapping === 'object' &&
                Object.keys(linkTargetValueMapping).length > 0
            ) {
                formData = applyLinkTargetValueMappingToFormData(
                    formData,
                    transactionExDtoRef.current,
                    linkTargetValueMapping as Record<string, unknown>,
                );
            }

            const { dictFieldEntityDataSource, dictFieldEntityDataMap } = buildFieldEntityMaps(formData, formStructureData, dataModel);
            setDataModel((prev: any) => ({
                ...prev,
                currentFormData: formData,
                dictFieldEntityDataSource,
                dictFieldEntityDataMap,
                doing_async: false,
            }));

            // Update tab label if we have display name (skip when embedded in another page, e.g. User Editor).
            // Skip when opened from search "link to data model" so "Open: {pk}" / title column is not replaced by TransactionName.
            if (
                !param2Obj.isEmbeddedByOtherPage &&
                !paramObj.preserveLinkTabTitle &&
                (formData?.Display || formData?.TransactionName)
            ) {
                dispatch(updateCurrentTabLabel(formData.Display || formData.TransactionName));
            }

        } catch (error) {
            console.error('Error loading form data:', error);
            if (!isStale()) {
                showError('Failed to load form data: ' + (error as Error).message);
                setDataModel((prev: any) => ({ ...prev, doing_async: false }));
            }
        } finally {
            dispatch(setIsNotBusy());
        }
    };

    // Prepare new form data (for new records)
    const prepareNewFormData = (formStructureData: any) => {
        if (!formStructureData) return;

        // Create empty form data structure based on form structure
        const newFormData: any = {
            IsDirty: false,
            IsShowSaveButton: true,
            TransactionId: transactionId ?? undefined,
            IsNew: true,
            DictOneToOneFields: {},
            DictOneToManyFields: {},
            DictSiblingOneToOneFields: {},
            RootUnitId: formStructureData.RootUnitId,
        };

        const { dictFieldEntityDataSource, dictFieldEntityDataMap } = buildFieldEntityMaps(newFormData, formStructureData, dataModel);
        setDataModel((prev: any) => ({
            ...prev,
            currentFormData: newFormData,
            dictFieldEntityDataSource,
            dictFieldEntityDataMap,
            doing_async: false,
            isLoading: false
        }));

        // Update tab label (skip when embedded)
        if (!param2Obj.isEmbeddedByOtherPage && formStructureData.TransactionName) {
            dispatch(updateCurrentTabLabel(`New ${formStructureData.TransactionName}`));
        }
    };

    // Main data loading function (can be called multiple times without re-loading DynamicLayout)
    const loadDataFromServer = async () => {
        if (!transactionId) return;
        const loadGeneration = ++loadGenerationRef.current;
        const isStale = () => loadGeneration !== loadGenerationRef.current;
        // Failsafe: never leave "Reloading form…" forever if a request hangs.
        const failsafeMs = 90000;
        const failsafeTimer = window.setTimeout(() => {
            if (loadGeneration !== loadGenerationRef.current) return;
            console.error('Form load timed out (generation ' + loadGeneration + ')');
            dispatch(setIsNotBusy());
            setDataModel((prev: any) => ({ ...prev, isLoading: false, doing_async: false }));
            showError('Form reload timed out. Please try Refresh again.');
        }, failsafeMs);

        try {
            dispatch(setIsBusy());
            setDataModel((prev: any) => ({ ...prev, isLoading: true }));

            // Ensure DynamicLayout is loaded first (has ForeignAppFormExDto.AppFormLayoutItemList)
            // Without it, form structure from getFormStructure lacks layout items → blank form
            let transactionExDto = transactionExDtoRef.current;
            if (!transactionExDto) {
                transactionExDto = await loadDynamicLayout();
                if (isStale()) return;
                if (transactionExDto) {
                    transactionExDtoRef.current = transactionExDto;
                }
            }

            if (transactionExDto) {
                // Extract TransactionOrganizedType and form structure from AppTransactionExDto
                const transactionOrganizedType = transactionExDto.TransactionOrganizedType;
                const foreignAppFormExDto = transactionExDto.ForeignAppFormExDto;

                // Also load form structure from existing API (for compatibility)
                const formStructureData = await loadFormStructure();
                if (isStale()) return;

                // Merge the form structure data with dynamic layout data
                if (formStructureData) {
                    const mergedFormStructure = {
                        ...formStructureData,
                        TransactionOrganizedType: transactionOrganizedType || formStructureData.TransactionOrganizedType,
                        ForeignAppFormExDto: foreignAppFormExDto || formStructureData.ForeignAppFormExDto,
                        TransactionId: transactionExDto.Id || formStructureData.TransactionId,
                        TransactionName: transactionExDto.TransactionName || formStructureData.TransactionName,
                        RootUnitId: transactionExDto.RootUnitId || formStructureData.RootUnitId,
                        IsAllowAccess: transactionExDto.IsAllowAccess,
                    };

                    formStructureDataRef.current = mergedFormStructure;
                    setDataModel((prev: any) => ({
                        ...prev,
                        currentFormStructure: mergedFormStructure
                    }));
                } else {
                    // If formStructureData is not available, use transactionExDto data
                    const enhancedFormStructure = {
                        TransactionOrganizedType: transactionOrganizedType,
                        ForeignAppFormExDto: foreignAppFormExDto,
                        TransactionId: transactionExDto.Id,
                        TransactionName: transactionExDto.TransactionName,
                        RootUnitId: transactionExDto.RootUnitId,
                        IsAllowAccess: transactionExDto.IsAllowAccess,
                    };

                    formStructureDataRef.current = enhancedFormStructure;
                    setDataModel((prev: any) => ({
                        ...prev,
                        currentFormStructure: enhancedFormStructure
                    }));
                }

                // Load form data (new vs edit is handled inside loadFormData for Angular parity)
                await loadFormData(formStructureDataRef.current, loadGeneration);
            } else {
                // Fallback to original method if DynamicLayout is not loaded yet
                const formStructureData = await loadFormStructure();
                if (isStale()) return;
                if (!formStructureData) return;

                // Load form data (new vs edit is handled inside loadFormData for Angular parity)
                await loadFormData(formStructureData, loadGeneration);
            }
        } catch (error) {
            console.error('Error loading data from server:', error);
            if (!isStale()) {
                showError((error as Error).message);
            }
        } finally {
            window.clearTimeout(failsafeTimer);
            dispatch(setIsNotBusy());
            // Only the latest load may clear the overlay — an older finish must not hide a newer load,
            // and an older late setIsLoading(true) path is ignored via loadGeneration checks above.
            if (!isStale()) {
                setDataModel((prev: any) => ({ ...prev, isLoading: false, doing_async: false }));
            }
        }
    };

    /**
     * Toolbar Refresh: reload form DATA only (reuse layout/structure already in memory).
     * Still runs GetFormData auto-execute (IsAutoExecuteOnFormOpen / open command) like a full load.
     */
    const refreshFormData = async () => {
        if (!transactionId) return;
        const structure = formStructureDataRef.current;
        // No structure yet — fall back to full load.
        if (!structure) {
            await loadDataFromServer();
            return;
        }

        const loadGeneration = ++loadGenerationRef.current;
        const isStale = () => loadGeneration !== loadGenerationRef.current;
        const failsafeTimer = window.setTimeout(() => {
            if (loadGeneration !== loadGenerationRef.current) return;
            console.error('Form refresh timed out (generation ' + loadGeneration + ')');
            dispatch(setIsNotBusy());
            setDataModel((prev: any) => ({ ...prev, isLoading: false, doing_async: false }));
            showError('Form reload timed out. Please try Refresh again.');
        }, 90000);

        try {
            dispatch(setIsBusy());
            setDataModel((prev: any) => ({ ...prev, isLoading: true }));
            await loadFormData(structure, loadGeneration);
        } finally {
            window.clearTimeout(failsafeTimer);
            dispatch(setIsNotBusy());
            if (!isStale()) {
                setDataModel((prev: any) => ({ ...prev, isLoading: false, doing_async: false }));
            }
        }
    };

    loadDataFromServerRef.current = loadDataFromServer;
    refreshFormDataRef.current = refreshFormData;

    const handleRefresh = useCallback(() => {
        void refreshFormDataRef.current();
    }, []);

    const handleReloadCurrentFormInner = useCallback(() => {
        if (!transactionId) return;
        // Clear cached dynamic layout so layout changes are picked up.
        try {
            const layoutCacheKey = `${transactionId}-${rootPrimaryKeyValue ?? ''}`;
            dynamicLayoutCacheRef.current.delete(layoutCacheKey);
        } catch {
            // ignore
        }
        transactionExDtoRef.current = null;
        formStructureDataRef.current = null;
        lastLoadedKeyRef.current = null;
        setHeaderReloadNonce((n) => n + 1);

        setDataModel((prev: any) => ({
            ...prev,
            currentFormStructure: null,
            currentFormData: null,
            dictChildTransactionUnitIdDataSource: {},
            dictGrandChildTransactionUnitIdDataSource: {},
            dictFieldEntityDataSource: {},
            dictFieldEntityDataMap: {},
            dictChangedUnitId: {},
            isLoading: true,
            doing_async: true,
        }));
        void loadDataFromServerRef.current();
    }, [transactionId, rootPrimaryKeyValue]);

    const handleReloadCurrentForm = handleReloadCurrentFormInner;

    // Angular formMasterDetailCtrl saveFormData: controllerModel.rootPrimaryKeyValue = data.Object.RootPrimaryKeyValue
    const handleAfterSave = useCallback(
        (savedFormData: any) => {
            if (!savedFormData) return;
            const rootPk = extractRootPkFromSavedFormData(
                savedFormData,
                transactionExDtoRef.current || dataModel?.currentFormStructure,
            );
            if (!rootPk) {
                appHelper.debugLog('handleAfterSave: no rootPk on save response', savedFormData);
                return;
            }

            const pkChanged = isEmptyFormRootPk(rootPrimaryKeyValue) ||
                String(rootPrimaryKeyValue ?? '') !== String(rootPk);

            // Clear cached layout/structure so the post-save reload fetches fresh data
            // (mirrors handleReloadCurrentForm, which we no longer call separately after save).
            try {
                dynamicLayoutCacheRef.current.delete(`${transactionId}-${rootPrimaryKeyValue ?? ''}`);
                dynamicLayoutCacheRef.current.delete(`${transactionId}-${rootPk}`);
            } catch {
                // ignore
            }
            transactionExDtoRef.current = null;
            formStructureDataRef.current = null;
            // Drop the new-form cache and load the saved record. The loading effect
            // sees the new id; an edit save (same id) reloads just below.
            lastLoadedKeyRef.current = null;
            skipFormCacheOnceRef.current = true;

            // Convert Create tab → Edit-open shape. Embedded FormGroup Create still needs
            // tab label + remembered PK (path stays TransactionFormGroup).
            stickyRootPkRef.current = String(rootPk).trim();
            const titleHint =
                savedFormData?.FormTitleDisplay ||
                savedFormData?.Display ||
                savedFormData?.TransactionName ||
                null;
            const editLabel = buildLinkTargetTabTitle(
                'Edit',
                Boolean(titleHint && String(titleHint).trim()),
                titleHint,
                rootPk,
            );
            if (pkChanged) {
                const activeTab = getCurrentActiveTab();
                if (activeTab?.tabKey) {
                    rememberWorkflowCreateRootPk(activeTab.tabKey, rootPk);
                    dispatch(updateTabLabel({ tabKey: activeTab.tabKey, label: editLabel }));
                }
                dispatch(updateCurrentTabLabel(editLabel));
            }
            if (!isEmbedded) {
                const ownerTabKey = resolveFormOwnerTabKey(
                    formOwnerTabKeyRef.current || getCurrentActiveTab()?.tabKey || null,
                    transactionId,
                );
                const ownerTab = ownerTabKey
                    ? store.getState().tabnav.tabs.find((t) => t.tabKey === ownerTabKey)
                    : null;
                const newPath = buildFormInstancePathWithRootPk(
                    ownerTab?.path || getReactPathForRouteCode('FormMasterDetail'),
                    rootPk,
                    {
                        ...paramObj,
                        id: paramObj?.id ?? transactionId,
                        isNavigatedFromTab: paramObj?.isNavigatedFromTab !== false,
                        preserveLinkTabTitle: false,
                    },
                );
                if (ownerTabKey) {
                    formOwnerTabKeyRef.current = ownerTabKey;
                    rememberWorkflowCreateRootPk(ownerTabKey, rootPk);
                    dispatch(updateTabPath({ tabKey: ownerTabKey, path: newPath, force: true }));
                    if (pkChanged) {
                        dispatch(updateTabLabel({ tabKey: ownerTabKey, label: editLabel }));
                    }
                } else {
                    dispatch(updateActiveTabPath(newPath));
                }
                const stillOnOwnerTab =
                    !ownerTabKey || getCurrentActiveTab()?.tabKey === ownerTabKey;
                if (stillOnOwnerTab) {
                    navigate(newPath, { replace: true });
                }
            }

            setControllerModel((prev: any) => ({
                ...prev,
                rootPrimaryKeyValue: rootPk,
                formRequestMode: 'Edit',
            }));
            setDataModel((prev: any) => ({
                ...prev,
                currentFormData: {
                    ...savedFormData,
                    RootPrimaryKeyValue: rootPk,
                    IsNew: false,
                    IsDirty: false,
                },
                rootIdInCache: rootPk,
            }));
            setParamObj((prev: any) => ({
                ...prev,
                param1: rootPk,
                preserveLinkTabTitle: false,
            }));

            try {
                onAfterSave?.(savedFormData);
            } catch {
                // parent optional
            }

            // Edit save (PK unchanged): reload once. First Save (pkChanged) reloads via effect.
            if (!pkChanged) {
                void loadDataFromServerRef.current();
            }
        },
        // eslint-disable-next-line react-hooks/exhaustive-deps
        [isEmbedded, dispatch, navigate, transactionId, rootPrimaryKeyValue, onAfterSave]
    );

    /** Apply command FormData in place (Angular executeServerCommandCallBack initLoadData) — no route/GetFormData reload. */
    const applyWorkflowCommandFormData = useCallback(
        (serverFormData: any) => {
            if (!serverFormData) return;
            let rootPk = serverFormData.RootPrimaryKeyValue;
            if (serverFormData.DataTransferFromMasterDetailDto?.RootPrimaryKeyValue != null) {
                rootPk = serverFormData.DataTransferFromMasterDetailDto.RootPrimaryKeyValue;
            }

            setControllerModel((prev: any) => ({
                ...prev,
                rootPrimaryKeyValue: rootPk ?? prev.rootPrimaryKeyValue,
                formRequestMode: rootPk != null && String(rootPk).trim() !== '' ? 'Edit' : prev.formRequestMode,
            }));

            setDataModel((prev: any) => ({
                ...prev,
                currentFormData: serverFormData,
                rootIdInCache: rootPk ?? prev.rootIdInCache,
            }));

            if (rootPk != null && String(rootPk).trim() !== '' && transactionId != null) {
                lastLoadedKeyRef.current = `${transactionId}-${rootPk}`;
            }

            setWorkflowMonitorPopup((prev) =>
                prev
                    ? {
                          ...prev,
                          rootPrimaryKeyValue: rootPk ?? prev.rootPrimaryKeyValue,
                      }
                    : prev,
            );
        },
        [transactionId],
    );

    const openWorkflowExecutionMonitor = useCallback((watchUntilComplete?: boolean) => {
        const tid = controllerModel?.transactionId ?? transactionId;
        const pk = controllerModel?.rootPrimaryKeyValue ?? rootPrimaryKeyValue;
        if (tid == null || pk == null || String(pk).trim() === '') return;
        setWorkflowMonitorPopup({
            popupZIndex: appHelper.getNextPopupZIndex(),
            workflowTransactionId: Number(tid),
            rootPrimaryKeyValue: pk,
            watchUntilComplete: watchUntilComplete === true,
        });
    }, [controllerModel?.rootPrimaryKeyValue, controllerModel?.transactionId, rootPrimaryKeyValue, transactionId]);

    // Load DynamicLayout once when transactionId changes (cached per transactionId)
    useEffect(() => {
        if (!transactionId) return;

        const loadDynamicLayoutOnce = async () => {
            const transactionExDto = await loadDynamicLayout();
            if (transactionExDto) {
                transactionExDtoRef.current = transactionExDto;

                // Extract and update form structure with TransactionOrganizedType
                const transactionOrganizedType = transactionExDto.TransactionOrganizedType;
                const foreignAppFormExDto = transactionExDto.ForeignAppFormExDto;

                if (formStructureDataRef.current) {
                    const enhancedFormStructure = {
                        ...formStructureDataRef.current,
                        TransactionOrganizedType: transactionOrganizedType,
                        ForeignAppFormExDto: foreignAppFormExDto,
                        TransactionId: transactionExDto.Id,
                        TransactionName: transactionExDto.TransactionName,
                        RootUnitId: transactionExDto.RootUnitId,
                        IsAllowAccess: transactionExDto.IsAllowAccess,
                    };
                    formStructureDataRef.current = enhancedFormStructure;
                    setDataModel((prev: any) => ({
                        ...prev,
                        currentFormStructure: enhancedFormStructure
                    }));
                }
            }
        };

        loadDynamicLayoutOnce();
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [transactionId]);

    // Load data from cache or server
    useEffect(() => {
        // Prefer form owner — active tab may already be Search after Create Save.
        const tabKey = formOwnerTabKeyRef.current || getCurrentActiveTab()?.tabKey || null;
        const isEmbeddedForm = isEmbedded || !!param2Obj?.isEmbeddedByOtherPage;
        // Template-header role must be part of the cache key: the same transaction/pk is often
        // loaded once as main (menu visible) and once as template header (menu hidden). Sharing
        // one cache entry overwrites isHideHeaderAndFooter / isTemplateHeader and duplicates MENU BAR.
        const formRole = param2Obj?.isTemplateHeader || param2Obj?.isHideHeaderAndFooter ? 'hdr' : 'main';
        const dataModelKey = tabKey
            ? (isEmbeddedForm
                ? `${tabKey}|form|${formRole}|${transactionId ?? ''}|${rootPrimaryKeyValue ?? ''}`
                : tabKey)
            : null;

        const skipCache = skipFormCacheOnceRef.current;
        if (skipCache) skipFormCacheOnceRef.current = false;

        // Create tab remount after auto-save: URL may still lack param1 while cache / bootstrap
        // already has ROOTPKID. Rehydrate param1 instead of calling GetNewFormData (Id=0).
        if (!isEmbeddedForm && tabKey && isEmptyFormRootPk(rootPrimaryKeyValue)) {
            const cachedForRecover = !skipCache && dataModelKey && !param2Obj?.skipFormTabCache
                ? getDataModelFromCache(dataModelKey)
                : null;
            const cachedSameTx =
                cachedForRecover?.controllerModel?.transactionId == null ||
                Number(cachedForRecover.controllerModel.transactionId) === Number(transactionId);
            const cachedPk = cachedSameTx ? extractRootPkFromFormCachePayload(cachedForRecover) : null;
            const recoverPk =
                cachedPk ||
                stickyRootPkRef.current ||
                getRememberedWorkflowCreateRootPk(tabKey);
            if (recoverPk) {
                stickyRootPkRef.current = recoverPk;
                rememberWorkflowCreateRootPk(tabKey, recoverPk);
                const newPath = buildFormInstancePathWithRootPk(
                    getReactPathForRouteCode('FormMasterDetail'),
                    recoverPk,
                    {
                        ...paramObj,
                        id: paramObj?.id ?? transactionId,
                        isNavigatedFromTab: paramObj?.isNavigatedFromTab !== false,
                        preserveLinkTabTitle: false,
                    },
                );
                dispatch(updateTabPath({ tabKey, path: newPath, force: true }));
                if (getCurrentActiveTab()?.tabKey === tabKey) {
                    navigate(newPath, { replace: true });
                }
                setParamObj((prev: any) =>
                    !isEmptyFormRootPk(prev?.param1) && String(prev.param1) === recoverPk
                        ? prev
                        : { ...prev, param1: recoverPk, preserveLinkTabTitle: false },
                );
                return;
            }
        }

        if (!skipCache && dataModelKey && !param2Obj?.skipFormTabCache) {
            const cachedDataModel = getDataModelFromCache(dataModelKey);
            if (cachedDataModel) {
                const cachedPk = cachedDataModel.controllerModel?.rootPrimaryKeyValue;
                const sameTx =
                    cachedDataModel.controllerModel?.transactionId === transactionId ||
                    String(cachedDataModel.controllerModel?.transactionId ?? '') === String(transactionId ?? '');
                const samePk = String(cachedPk ?? '') === String(rootPrimaryKeyValue ?? '');
                // Only use cache if it's for the same transactionId and rootPrimaryKeyValue
                if (sameTx && samePk) {
                    // Always overlay live param2 role flags — never trust cached toolbar visibility.
                    setControllerModel({
                        ...cachedDataModel.controllerModel,
                        param2Obj,
                        isPreview: Boolean(param2Obj?.isPreview),
                        isPrint: Boolean(param2Obj?.isPrint),
                        isConfigTestRun: Boolean(param2Obj?.isPreview),
                        isFormImportTemplate: Boolean(param2Obj?.isFormImportTemplate),
                        isFilePropertyEdit: Boolean(param2Obj?.isFilePropertyEdit),
                        opennedFormAutoExecuteCommandId: param2Obj?.opennedFormAutoExecuteCommandId || null,
                        isTemplateHeader: Boolean(param2Obj?.isTemplateHeader),
                        TemplateHeaderName: param2Obj?.TemplateHeaderName || '',
                    });
                    setDataModel(cachedDataModel.dataModel);
                    formStructureDataRef.current = cachedDataModel.formStructureData;
                    // Restore transactionExDto from cache if available
                    if (cachedDataModel.transactionExDto) {
                        transactionExDtoRef.current = cachedDataModel.transactionExDto;
                    }
                    lastLoadedKeyRef.current = `${transactionId}-${rootPrimaryKeyValue}`;
                    return;
                }
            }
        }

        // Dedup guard (ALWAYS active): if this effect re-runs for the same form key
        // (e.g. handleAfterSave updated the route/paramObj after a save), do not load
        // again. Explicit reload paths reset lastLoadedKeyRef (to null or a new key)
        // when they intentionally want a fresh load.
        const loadKey = `${transactionId}-${rootPrimaryKeyValue}`;
        if (lastLoadedKeyRef.current === loadKey) {
            return;
        }
        lastLoadedKeyRef.current = loadKey;

        // Load from server (will use transactionExDtoRef if already loaded)
        void loadDataFromServerRef.current();
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [transactionId, rootPrimaryKeyValue, isEmbedded, param2Obj?.isEmbeddedByOtherPage, param2Obj?.isTemplateHeader, param2Obj?.isHideHeaderAndFooter, param2Obj?.skipFormTabCache]);

    // Snapshot for tab cache — keep reactive so useTabDataAutoCache sees field edits.
    const formCachePayload = useMemo(() => {
        const isDataLoaded = !dataModel.isLoading && !dataModel.doing_async;
        const hasData = dataModel.currentFormData || dataModel.currentFormStructure;
        if (!isDataLoaded || !hasData) return null;
        return {
            controllerModel,
            dataModel,
            formStructureData: formStructureDataRef.current,
            transactionExDto: transactionExDtoRef.current,
        };
    }, [
        controllerModel,
        dataModel,
        dataModel.isLoading,
        dataModel.doing_async,
        dataModel.currentFormData,
        dataModel.currentFormStructure,
    ]);

    const formCacheKey = useMemo(() => {
        const tabKey = getCurrentActiveTab()?.tabKey || null;
        if (!tabKey || !transactionId) return undefined;
        const isEmbeddedForm = isEmbedded || !!param2Obj?.isEmbeddedByOtherPage;
        if (isEmbeddedForm) {
            const formRole = param2Obj?.isTemplateHeader || param2Obj?.isHideHeaderAndFooter ? 'hdr' : 'main';
            return `${tabKey}|form|${formRole}|${transactionId}|${rootPrimaryKeyValue ?? ''}`;
        }
        return tabKey;
    }, [transactionId, rootPrimaryKeyValue, isEmbedded, param2Obj?.isEmbeddedByOtherPage, param2Obj?.isTemplateHeader, param2Obj?.isHideHeaderAndFooter]);

    // Auto-cache standalone and embedded forms (Form Group left-nav remount / tab switch).
    useTabDataAutoCache(formCachePayload, formCacheKey);




    // Check if access is allowed - get from transactionExDtoRef (standalone, not in dataModel)
    // Note: useMemo dependency on ref.current won't trigger re-renders, but that's OK since ref persists
    const isAllowAccess = useMemo(() => {
        return transactionExDtoRef.current?.IsAllowAccess ??
            dataModel.currentFormStructure?.IsAllowAccess ??
            true; // Default to true if not available
    }, [dataModel.currentFormStructure]); // Only depend on dataModel, ref.current is stable

    // Determine if we have form structure data
    const hasFormStructure = !!(dataModel.currentFormStructure || formStructureDataRef.current);

    // Auto-print when opened in print mode (Angular: IsLoadingPrintForm / print view).
    // Only run once per mount to avoid repeat prints on re-render.
    const hasAutoPrintedRef = useRef(false);
    useEffect(() => {
        const isPrintMode = Boolean(controllerModel?.param2Obj?.isPrint);
        if (!isPrintMode) return;
        if (hasAutoPrintedRef.current) return;
        const isLoaded = !dataModel.isLoading && !dataModel.doing_async && hasFormStructure;
        if (!isLoaded) return;
        hasAutoPrintedRef.current = true;
        // Let layout settle before printing to avoid empty / partial output.
        setTimeout(() => {
            try {
                window.print();
            } catch {
                // ignore
            }
        }, 300);
    }, [controllerModel?.param2Obj?.isPrint, dataModel.isLoading, dataModel.doing_async, hasFormStructure]);




    // Get form layout type (reserved for layout switching)
    const _formLayoutType = useMemo(() => {
        return dataModel.currentFormStructure?.ForeignAppFormExDto?.LayoutType ||
            formStructureDataRef.current?.ForeignAppFormExDto?.LayoutType;
    }, [dataModel.currentFormStructure]);

    // Handle main body click (for closing popups, etc.)
    const handleMainBodyClick = (e: React.MouseEvent) => {
        // TODO: Implement main body click logic
    };

    // Handle main body keydown
    const handleMainBodyKeyDown = (e: React.KeyboardEvent) => {
        // TODO: Implement keyboard shortcuts
    };

    if (!isAllowAccess) {
        return (
            <div className={`w-full h-full flex items-center justify-center ${theme.default}`}>
                <div className="text-red-500 p-5">
                    Data Model "{dataModel.currentFormStructure?.TransactionName || 'Unknown'}": Access Denied
                </div>
            </div>
        );
    }

    const isTemplateHeader = Boolean(controllerModel?.isTemplateHeader);

    return (
        <div
            className={`w-full ${isTemplateHeader ? 'h-auto' : 'h-full'} flex ${theme.default}`}
            style={{ position: 'relative' }}
            onMouseDown={handleMainBodyClick}
            onKeyDown={handleMainBodyKeyDown}
        >
            {/* Main Form Container - no left border when embedded in file properties.
                Template headers live in an auto-height portal; h-full + flex-auto + min-h-0
                would collapse the field body to 0px while the title bar still shows. */}
            <div
                className={`${isTemplateHeader ? 'w-full h-auto overflow-visible' : 'flex-auto h-full overflow-auto'} ${theme.mainContentSection} ${controllerModel?.isFilePropertyEdit ? 'border-l-0' : ''}`}
                style={isTemplateHeader ? undefined : { flex: '1 0' }}
            >
                {/* Initial load only: keep the form (and Configurator chat) mounted during reload
                    so host-tool callbacks can finish and labels/metadata can refresh in place. */}
                {dataModel.isLoading && !hasFormStructure && (
                    <div className="flex items-center justify-center h-full">
                        <div className="text-gray-500">Loading form data...</div>
                    </div>
                )}

                {hasFormStructure && (
                    <div className={`relative ${isTemplateHeader ? 'w-full h-auto' : 'h-full w-full'}`}>
                        {dataModel.isLoading && (
                            <div className="absolute inset-0 z-10 flex items-center justify-center bg-black/10 pointer-events-none">
                                <div className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.mainContentSection}`}>
                                    Reloading form…
                                </div>
                            </div>
                        )}
                        <MasterDetailEditLayoutForm
                            controllerModel={controllerModel}
                            dataModel={dataModel}
                            formStructureData={formStructureDataRef.current || dataModel.currentFormStructure}
                            transactionExDto={transactionExDtoRef.current}
                            onDataModelChange={setDataModel}
                            onRefresh={handleRefresh}
                            onReloadCurrentForm={handleReloadCurrentForm}
                            onConfigReload={handleReloadCurrentForm}
                            onSave={handleAfterSave}
                            onApplyWorkflowCommandFormData={applyWorkflowCommandFormData}
                            onOpenWorkflowExecutionMonitor={openWorkflowExecutionMonitor}
                            onToggleFormConfigButtons={toggleFormConfigButtons}
                            onFormActionApiReady={onFormActionApiReady}
                            additionalFormActionApis={additionalFormActionApis}
                            additionalFormCanSave={additionalFormCanSave}
                            additionalFormIsDirty={additionalFormIsDirty}
                            onTemplateHeaderContainerReady={handleTemplateHeaderContainerReady}
                        />
                    </div>
                )}

                {templateHeaderContainerEl && templateHeaderForms.length > 0 && templateHeaderForms.map((hdr) => {
                    const portalKey = `${hdr.key}#${headerReloadNonce}`;
                    const hdrForReload: TemplateHeaderEmbeddedForm = {
                        ...hdr,
                        key: portalKey,
                        param2: {
                            ...(hdr.param2 || {}),
                            skipFormTabCache: headerReloadNonce > 0,
                        },
                    };
                    return createPortal(
                        <TemplateHeaderEmbeddedForm
                            key={portalKey}
                            hdr={hdrForReload}
                            onApiReady={registerHeaderFormApi}
                            onApiUnmount={unregisterHeaderFormApi}
                            onSaveStateChange={handleHeaderSaveStateChange}
                            forceEnableFormConfigButtons={controllerModel.isEnableFormConfigButtons}
                        />,
                        templateHeaderContainerEl,
                        portalKey,
                    );
                })}

                {/* Show message when no form structure and not loading */}
                {!dataModel.isLoading && !hasFormStructure && !dataModel.doing_async && (
                    <div className="flex items-center justify-center h-full">
                        <div className="text-gray-500">No form structure available.</div>
                    </div>
                )}
            </div>

            {/* Right Side Box (for conversation/workflow) - TODO: Implement */}
            {/* This will be implemented later based on AngularJS logic */}

            {workflowMonitorPopup && (
                <EmbeddedLinkedPopupFrame
                    zIndex={workflowMonitorPopup.popupZIndex}
                    title="Workflow Execution Monitor"
                    frameInstanceKey={workflowMonitorPopup.popupZIndex}
                    defaultWidth="min(1100px, 95vw)"
                    defaultHeight="min(720px, 90vh)"
                    toolbarTrailing={
                        <button
                            type="button"
                            className={`rounded-[4px] p-1.5 ${theme.button_default}`}
                            onClick={() => setWorkflowMonitorPopup(null)}
                            title="Close"
                            aria-label="Close"
                        >
                            <i className="fa-solid fa-xmark" aria-hidden />
                        </button>
                    }
                >
                    <WorkflowExecutionMonitor
                        embedded={{
                            workflowTransactionId: workflowMonitorPopup.workflowTransactionId,
                            rootPrimaryKeyValue: workflowMonitorPopup.rootPrimaryKeyValue,
                            watchUntilComplete: workflowMonitorPopup.watchUntilComplete,
                        }}
                    />
                </EmbeddedLinkedPopupFrame>
            )}
        </div>
    );
};

export default FormMasterDetail;
