import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { CollectionView } from '@mescius/wijmo';
import { DataMap } from '@mescius/wijmo.grid';
import { FlexGrid, FlexGridColumn } from '@mescius/wijmo.react.grid';
import { FlexGridFilter } from '@mescius/wijmo.react.grid.filter';
import { useTheme } from '../../../../redux/hooks/useTheme';
import { useErrorMessage } from '../../../../redux/hooks/useErrorMessage';
import { useEnumValues } from '../../../../hooks/useEnumDictionary';
import { searchSvc } from '../../../../webapi/searchSvc';
import DataSetEditor from '../../../dbmgt/DataSetEditor';
import { EmbeddedLinkedPopupFrame } from '../../../formMgt/EmbeddedLinkedPopupFrame';
import { PopupModalOverlay } from '../../../formMgt/PopupModalOverlay';
import SearchEditor from '../../../search/SearchEditor';

export function BatchCommandSettingSection(props: {
  hierarchy: any;
  action: any;
  rootLevelAllFieldLookUpList: any[];
  onMarkChange: () => void;
}) {
  const { theme } = useTheme();
  const { showError } = useErrorMessage();
  const batchSourceFromEnum = useEnumValues('EmAppBatchCommandSourceFrom');

  const { hierarchy, action, rootLevelAllFieldLookUpList, onMarkChange } = props;

  // Batch command pickers (Angular parity: popup selector + on-the-fly editor)
  const [isDataSetPickerOpen, setIsDataSetPickerOpen] = useState(false);
  const [isSearchPickerOpen, setIsSearchPickerOpen] = useState(false);
  const [dataSetPickerFilter, setDataSetPickerFilter] = useState('');
  const [searchPickerFilter, setSearchPickerFilter] = useState('');
  const [dataSetPickerPreviewId, setDataSetPickerPreviewId] = useState<number | null>(null);
  const [allDataSetList, setAllDataSetList] = useState<any[]>([]);
  const [allSearchList, setAllSearchList] = useState<any[]>([]);
  const [batchSearchDisplayCache, setBatchSearchDisplayCache] = useState<Record<string, string>>({});
  /** Keep DataSet label even if the full list is not loaded / remounted. */
  const [batchDataSetDisplayCache, setBatchDataSetDisplayCache] = useState<Record<string, string>>({});
  const batchDataSetDisplayCacheRef = useRef(batchDataSetDisplayCache);
  batchDataSetDisplayCacheRef.current = batchDataSetDisplayCache;
  const [dataSetColumnOptions, setDataSetColumnOptions] = useState<Array<{ Id: string; Display: string }>>([]);
  const [searchViewFieldOptions, setSearchViewFieldOptions] = useState<Array<{ Id: number; Display: string }>>([]);
  const [popupDatasetEditorId, setPopupDatasetEditorId] = useState<number | null>(null);
  /** Create-new DataSet popup (embedded editor; Save & Close assigns it to the task). */
  const [isCreateDatasetOpen, setIsCreateDatasetOpen] = useState(false);
  const [popupSearchEditorId, setPopupSearchEditorId] = useState<number | null>(null);

  const asDtoList = useCallback((raw: any): any[] => {
    if (Array.isArray(raw)) return raw;
    if (Array.isArray(raw?.InternalItems)) return raw.InternalItems;
    if (Array.isArray(raw?.Items)) return raw.Items;
    return [];
  }, []);

  // Batch command: Search filter value mapping popup (Angular: BatchSearchCriterialMappingPopup + DictBatchSearchCrietraIdAndTransFieldId)
  const [isBatchSearchCriteriaMappingOpen, setIsBatchSearchCriteriaMappingOpen] = useState(false);
  const [batchSearchCriteriaMappingCV] = useState(() => new CollectionView<any>([]));
  const [batchSearchCriteriaDataMap, setBatchSearchCriteriaDataMap] = useState<DataMap | null>(null);
  const [batchSearchTransFieldDataMap, setBatchSearchTransFieldDataMap] = useState<DataMap | null>(null);

  const normalizeDisplay = useCallback((obj: any): string => {
    if (!obj) return '';
    return (
      obj?.Display ??
      obj?.Name ??
      obj?.DisplayText ??
      obj?.DisplayName ??
      obj?.SearchName ??
      obj?.DataSetName ??
      String(obj?.Id ?? '')
    );
  }, []);

  const cacheDataSetDisplay = useCallback(
    (dataSetId: number, dtoOrName?: any) => {
      const sid = String(dataSetId);
      let label = '';
      if (typeof dtoOrName === 'string' && dtoOrName.trim()) {
        label = dtoOrName.trim();
      } else if (dtoOrName && typeof dtoOrName === 'object') {
        label = normalizeDisplay(dtoOrName);
      }
      if (!label || label === sid) return;
      setBatchDataSetDisplayCache((prev) => {
        const next = `${label} (${sid})`;
        if (prev[sid] === next) return prev;
        return { ...prev, [sid]: next };
      });
    },
    [normalizeDisplay],
  );

  const refreshDataSetList = useCallback(async () => {
    const raw = await searchSvc.retrieveAllAppDataSetEntityDto();
    const list = asDtoList(raw);
    setAllDataSetList(list);
    return list;
  }, [asDtoList]);

  const allDataSetListRef = useRef(allDataSetList);
  allDataSetListRef.current = allDataSetList;

  const ensureDataSetListLoaded = useCallback(async () => {
    if (allDataSetListRef.current.length > 0) return allDataSetListRef.current;
    return refreshDataSetList();
  }, [refreshDataSetList]);

  const ensureSearchListLoaded = useCallback(async () => {
    if (allSearchList.length > 0) return;
    const raw = await searchSvc.retrieveAllAppSearchDto(null);
    setAllSearchList(asDtoList(raw));
  }, [allSearchList.length, asDtoList]);

  const mapColumnsToOptions = useCallback((cols: any): Array<{ Id: string; Display: string }> => {
    const list = asDtoList(cols);
    return list
      .map((c: any) => {
        // LookupItemDto: Id = column name, Display = data type (QueryText/SP).
        const fieldName = c?.Id ?? c?.Name ?? c?.ColumnName ?? c?.DbcolumnName ?? null;
        if (fieldName == null || String(fieldName).trim() === '') return null;
        const typeHint = c?.Display ?? c?.DisplayText ?? '';
        const label =
          typeHint && String(typeHint) !== String(fieldName)
            ? `${fieldName} (${typeHint})`
            : String(fieldName);
        return { Id: String(fieldName), Display: label };
      })
      .filter((x: any): x is { Id: string; Display: string } => x != null);
  }, [asDtoList]);

  /** Per-DataSetId column cache — avoid RetrieveQueryColumnList on every dropdown open. */
  const dataSetColumnsCacheRef = useRef<Record<string, Array<{ Id: string; Display: string }>>>({});
  const dataSetColumnsInflightRef = useRef<Map<string, Promise<Array<{ Id: string; Display: string }>>>>(new Map());
  const loadedColumnsForDataSetIdRef = useRef<number | null>(null);

  const loadDataSetColumnsForBatch = useCallback(async (
    dataSetId: number | null,
    opts?: { quiet?: boolean; force?: boolean },
  ) => {
    if (!dataSetId) {
      loadedColumnsForDataSetIdRef.current = null;
      setDataSetColumnOptions([]);
      return;
    }
    const sid = String(dataSetId);

    if (!opts?.force && dataSetColumnsCacheRef.current[sid]) {
      loadedColumnsForDataSetIdRef.current = dataSetId;
      setDataSetColumnOptions(dataSetColumnsCacheRef.current[sid]);
      return;
    }

    // Dedupe concurrent requests for the same DataSetId (effect + select).
    const inflight = !opts?.force ? dataSetColumnsInflightRef.current.get(sid) : undefined;
    if (inflight) {
      const options = await inflight;
      loadedColumnsForDataSetIdRef.current = dataSetId;
      setDataSetColumnOptions(options);
      return;
    }

    const fetchPromise = (async () => {
      let options = mapColumnsToOptions(await searchSvc.retrieveQueryColumnList(sid));

      // Fallback: load DTO then derive columns (helps when GET-by-id schema path fails transiently).
      if (options.length === 0) {
        const dto = await searchSvc.retrieveOneAppDataSetExDto(sid, false);
        if (dto) {
          cacheDataSetDisplay(dataSetId, dto);
          options = mapColumnsToOptions(await searchSvc.retrieveDataSetQueryColumnList(dto));
        }
      }
      dataSetColumnsCacheRef.current[sid] = options;
      return options;
    })();

    dataSetColumnsInflightRef.current.set(sid, fetchPromise);
    try {
      const options = await fetchPromise;
      loadedColumnsForDataSetIdRef.current = dataSetId;
      setDataSetColumnOptions(options);
      if (!opts?.quiet && options.length === 0) {
        showError(
          'No columns returned for this DataSet. Open the DataSet editor, verify the query/schema, Save, then try again.',
        );
      }
    } catch (e: any) {
      delete dataSetColumnsCacheRef.current[sid];
      loadedColumnsForDataSetIdRef.current = null;
      setDataSetColumnOptions([]);
      if (!opts?.quiet) {
        showError(e?.message || 'Failed to load DataSet columns');
      }
    } finally {
      dataSetColumnsInflightRef.current.delete(sid);
    }
  }, [cacheDataSetDisplay, mapColumnsToOptions, showError]);

  /** Assign DataSet to the iteration task and mark the command dirty (parent Save persists it). */
  const applyBatchDataSetSelection = useCallback(
    async (dataSetId: number, displayHint?: any) => {
      if (!action || !dataSetId) return;
      action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
      action.ActionAttribute.BatchCommandDataSetId = dataSetId;
      action.ActionAttribute.BatchCommandSourceDataSetFieldName = null;
      if (displayHint) cacheDataSetDisplay(dataSetId, displayHint);
      try {
        const list = await refreshDataSetList();
        const fromList = list.find((x: any) => Number(x?.Id) === Number(dataSetId));
        if (fromList) cacheDataSetDisplay(dataSetId, fromList);
      } catch {
        // keep existing list / cache; display falls back to id only if cache missing
      }
      // New selection — force refresh so we don't reuse another DataSet's cache slot incorrectly.
      await loadDataSetColumnsForBatch(dataSetId, { force: true, quiet: true });
      onMarkChange();
    },
    [action, cacheDataSetDisplay, loadDataSetColumnsForBatch, onMarkChange, refreshDataSetList],
  );

  const loadSearchViewFieldsForBatch = useCallback(async (searchId: number | null) => {
    if (!searchId) {
      setSearchViewFieldOptions([]);
      return;
    }
    try {
      const resolveSearchViewId = (searchEx: any): number | null => {
        const candidates = [
          searchEx?.DefaultSearchViewId,
          searchEx?.DefaultViewId,
          searchEx?.SearchViewId,
          searchEx?.AppSearchViewId,
        ].filter((x) => x != null);
        if (candidates.length) return Number(candidates[0]);
        const list = searchEx?.AppSearchViewList ?? searchEx?.AppSearchViewDtoList ?? [];
        const first = Array.isArray(list) ? list[0] : null;
        const id = first?.Id ?? first?.SearchViewId ?? first?.AppSearchViewId ?? null;
        return id != null ? Number(id) : null;
      };

      const searchEx = await searchSvc.retrieveOneAppSearchExDto(String(searchId));
      const viewId = resolveSearchViewId(searchEx);
      if (!viewId) {
        setSearchViewFieldOptions([]);
        return;
      }
      const viewDto = await searchSvc.retrieveOneAppSearchViewExDto(String(viewId));
      const list = Array.isArray(viewDto?.AppSearchViewFieldList) ? viewDto.AppSearchViewFieldList : [];
      const options = list
        .map((f: any) => ({
          Id: Number(f?.Id ?? f?.SearchViewFieldId ?? f?.FieldId ?? 0),
          Display: String(f?.DisplayText ?? f?.SysTableFiledPath ?? f?.DisplayName ?? f?.FieldName ?? f?.Id ?? ''),
        }))
        .filter((x: any) => x?.Id);
      setSearchViewFieldOptions(options);
    } catch {
      setSearchViewFieldOptions([]);
    }
  }, []);

  const dataSetPickerList = useMemo(() => {
    const arr = allDataSetList || [];
    const filter = String(dataSetPickerFilter ?? '').trim().toLowerCase();
    if (!filter) return arr;
    return arr.filter((x: any) => normalizeDisplay(x).toLowerCase().includes(filter) || String(x?.Id ?? '').toLowerCase().includes(filter));
  }, [allDataSetList, dataSetPickerFilter, normalizeDisplay]);

  const searchPickerList = useMemo(() => {
    const arr = allSearchList || [];
    const filter = String(searchPickerFilter ?? '').trim().toLowerCase();
    if (!filter) return arr;
    return arr.filter((x: any) => normalizeDisplay(x).toLowerCase().includes(filter) || String(x?.Id ?? '').toLowerCase().includes(filter));
  }, [allSearchList, searchPickerFilter, normalizeDisplay]);

  // Ensure BatchCommandSearch shows "Name (Id)" even before opening picker.
  useEffect(() => {
    const isBatch = !!action?.ActionAttribute?.IsBatchCommand;
    const isSearchType =
      Number(action?.ActionAttribute?.BatchCommandSourceFromType ?? 1) === Number(batchSourceFromEnum?.Search ?? 2);
    const id = action?.ActionAttribute?.BatchCommandSearchId ?? null;
    if (!isBatch || !isSearchType || !id) return;
    const sid = String(id);
    const fromList = allSearchList.find((x: any) => String(x?.Id ?? '') === sid);
    if (fromList) return;
    if (batchSearchDisplayCache[sid]) return;
    (async () => {
      try {
        await ensureSearchListLoaded();
      } catch {
        // ignore
      }
    })();
  }, [
    action?.ActionAttribute?.IsBatchCommand,
    action?.ActionAttribute?.BatchCommandSourceFromType,
    action?.ActionAttribute?.BatchCommandSearchId,
    batchSourceFromEnum?.Search,
    allSearchList,
    batchSearchDisplayCache,
    ensureSearchListLoaded,
    action,
  ]);

  // Eager-load DataSet label + columns when iteration DataSet is set (do not wait for select onFocus —
  // native <select> opens before async options arrive and looks empty).
  const batchDataSetId = action?.ActionAttribute?.IsBatchCommand
    ? action?.ActionAttribute?.BatchCommandDataSetId ?? null
    : null;
  const isBatchDataSetSource =
    Number(action?.ActionAttribute?.BatchCommandSourceFromType ?? 1) === Number(batchSourceFromEnum?.DataSet ?? 1);

  useEffect(() => {
    if (!batchDataSetId || !isBatchDataSetSource) {
      loadedColumnsForDataSetIdRef.current = null;
      setDataSetColumnOptions([]);
      return;
    }
    const id = Number(batchDataSetId);
    let cancelled = false;

    // Load columns once per DataSetId (cached). Do not refetch when effect deps churn.
    if (loadedColumnsForDataSetIdRef.current !== id || !dataSetColumnsCacheRef.current[String(id)]) {
      void loadDataSetColumnsForBatch(id, { quiet: true });
    } else {
      setDataSetColumnOptions(dataSetColumnsCacheRef.current[String(id)]);
    }

    (async () => {
      try {
        const list = await ensureDataSetListLoaded();
        if (cancelled) return;
        const fromList = (list || []).find((x: any) => Number(x?.Id) === id);
        if (fromList) {
          cacheDataSetDisplay(id, fromList);
        } else if (!batchDataSetDisplayCacheRef.current[String(id)]) {
          const dto = await searchSvc.retrieveOneAppDataSetExDto(String(id), false);
          if (!cancelled && dto) cacheDataSetDisplay(id, dto);
        }
      } catch {
        // ignore label resolution errors; Id still shown
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [batchDataSetId, isBatchDataSetSource, ensureDataSetListLoaded, cacheDataSetDisplay, loadDataSetColumnsForBatch]);

  const openBatchSearchCriteriaMappingPopup = useCallback(
    async (searchId: number) => {
      if (!action) return;
      try {
        const searchData = await searchSvc.retrieveOneSearch(String(searchId), false);
        const criterias = Array.isArray(searchData?.Criterias) ? searchData.Criterias : [];
        const dictOrgMapping = (action?.ActionAttribute as any)?.DictBatchSearchCrietraIdAndTransFieldId || {};
        const mappingList = criterias.map((c: any) => ({
          criteiaId: c?.SearcDCUID ?? null,
          transFieldId: dictOrgMapping?.[c?.SearcDCUID] ?? null,
        }));
        const transFieldLookupList = (rootLevelAllFieldLookUpList || []).map((f: any) => ({
          Id: f?.Id,
          ShortDisplay: f?.ShortDisplay ?? f?.Display ?? String(f?.Id ?? ''),
        }));
        setBatchSearchCriteriaDataMap(new DataMap(criterias, 'SearcDCUID', 'Display'));
        setBatchSearchTransFieldDataMap(new DataMap(transFieldLookupList, 'Id', 'ShortDisplay'));
        batchSearchCriteriaMappingCV.sourceCollection = mappingList;
        batchSearchCriteriaMappingCV.refresh();
        setIsBatchSearchCriteriaMappingOpen(true);
      } catch (e: any) {
        showError(e?.message || 'Failed to load search criterias');
      }
    },
    [action, batchSearchCriteriaMappingCV, rootLevelAllFieldLookUpList, showError]
  );

  const applyBatchSearchCriteriaMapping = useCallback(() => {
    if (!action) return;
    const list = (batchSearchCriteriaMappingCV.sourceCollection as any[]) || [];
    const dict: Record<string, number> = {};
    list.forEach((m: any) => {
      if (m?.criteiaId && m?.transFieldId) {
        dict[String(m.criteiaId)] = Number(m.transFieldId);
      }
    });
    action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
    (action.ActionAttribute as any).DictBatchSearchCrietraIdAndTransFieldId = dict;
    onMarkChange();
    setIsBatchSearchCriteriaMappingOpen(false);
  }, [action, batchSearchCriteriaMappingCV, onMarkChange]);

  if (!action) return null;

  return (
    <>
      <div className="flex flex-col gap-2 min-w-0">
          <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
            <label className={`text-xs ${theme.label}`}>Is Iteration Task</label>
            <label className="flex items-center gap-2 text-xs">
              <input
                type="checkbox"
                checked={!!action.ActionAttribute?.IsBatchCommand}
                onChange={(e) => {
                  action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
                  action.ActionAttribute.IsBatchCommand = e.target.checked;
                  if (e.target.checked && !action.ActionAttribute.BatchCommandSourceFromType) {
                    action.ActionAttribute.BatchCommandSourceFromType = 1;
                  }
                  onMarkChange();
                }}
              />
              <span className={theme.label}>Enable</span>
            </label>
          </div>

          {action.ActionAttribute?.IsBatchCommand ? (
            <div className="flex flex-col gap-2">
              <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
                <label className={`text-xs ${theme.label}`}>Iteration Task Source Type</label>
                <select
                  className={`w-full max-w-72 min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
                  value={Number(action.ActionAttribute?.BatchCommandSourceFromType ?? 1)}
                  onChange={(e) => {
                    action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
                    action.ActionAttribute.BatchCommandSourceFromType = Number(e.target.value);
                    action.ActionAttribute.BatchCommandDataSetId = null;
                    action.ActionAttribute.BatchCommandSearchId = null;
                    action.ActionAttribute.BatchCommandSourceViewFieldId = null;
                    action.ActionAttribute.BatchCommandSourceDataSetFieldName = null;
                    action.ActionAttribute.ForeachLoopSourceUnitId = null;
                    onMarkChange();
                  }}
                  title="Batch source"
                >
                  <option value={Number(batchSourceFromEnum?.DataSet ?? 1)}>DataSet</option>
                  <option value={Number(batchSourceFromEnum?.Search ?? 2)}>Search</option>
                  <option value={Number(batchSourceFromEnum?.ChildUnit ?? 3)}>ChildUnit</option>
                </select>
              </div>

             

              {Number(action.ActionAttribute?.BatchCommandSourceFromType ?? 1) === Number(batchSourceFromEnum?.DataSet ?? 1) ? (
                <>
                  <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
                    <label className={`text-xs ${theme.label}`}>Iteration Task DataSet</label>
                    <div className="flex items-center gap-2 min-w-0">
                      <button
                        type="button"
                        className={`text-xs underline ${theme.label}`}
                        title="Select DataSet"
                        onClick={async () => {
                          try {
                            await ensureDataSetListLoaded();
                          } catch (e: any) {
                            showError(e?.message || 'Failed to load dataset list');
                          }
                          setIsDataSetPickerOpen(true);
                        }}
                      >
                        {(() => {
                          const id = action.ActionAttribute?.BatchCommandDataSetId ?? null;
                          if (!id) return '(Select)';
                          const sid = String(id);
                          if (batchDataSetDisplayCache[sid]) return batchDataSetDisplayCache[sid];
                          const ds = allDataSetList.find((x: any) => Number(x?.Id) === Number(id));
                          return ds ? `${normalizeDisplay(ds)} (${ds?.Id})` : sid;
                        })()}
                      </button>
                      {action.ActionAttribute?.BatchCommandDataSetId ? (
                        <button
                          type="button"
                          className={`w-7 h-7 rounded ${theme.button_default} text-xs`}
                          title="Edit DataSet"
                          onClick={() => {
                            const id = action.ActionAttribute?.BatchCommandDataSetId ?? null;
                            if (!id) return;
                            setPopupDatasetEditorId(Number(id));
                          }}
                        >
                          <i className="fa-solid fa-pen-to-square" aria-hidden />
                        </button>
                      ) : null}
                      <button
                        type="button"
                        className={`w-7 h-7 rounded ${theme.button_default} text-xs`}
                        title="Create new DataSet"
                        onClick={() => setIsCreateDatasetOpen(true)}
                      >
                        <i className="fa-solid fa-plus" aria-hidden />
                      </button>
                    </div>
                  </div>

                  {!!action.ActionAttribute?.BatchCommandDataSetId ? (
                    <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
                      <label className={`text-xs ${theme.label}`}>Iteration Loop Key DataSet Field</label>
                      <select
                        className={`w-full max-w-72 min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
                        value={action.ActionAttribute?.BatchCommandSourceDataSetFieldName ?? ''}
                        onChange={(e) => {
                          action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
                          action.ActionAttribute.BatchCommandSourceDataSetFieldName = e.target.value || null;
                          onMarkChange();
                        }}
                      >
                        <option value="">
                          {dataSetColumnOptions.length === 0 ? '(No columns — check DataSet)' : '(Select)'}
                        </option>
                        {dataSetColumnOptions.map((c) => (
                          <option key={c.Id} value={c.Id}>
                            {c.Display}
                          </option>
                        ))}
                      </select>
                    </div>
                  ) : null}
                </>
              ) : null}

              {Number(action.ActionAttribute?.BatchCommandSourceFromType ?? 1) === Number(batchSourceFromEnum?.Search ?? 2) ? (
                <>
                  <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
                    <label className={`text-xs ${theme.label}`}>Iteration Task Search</label>
                    <div className="w-full max-w-72 min-w-0">
                      <div className="flex items-stretch w-full">
                        <div
                          className={`w-1 flex-auto min-w-0 h-7 px-2 text-[11px] border border-r-0 rounded-l-[4px] ${theme.inputBox} flex items-center overflow-hidden`}
                          title="Click to edit search"
                        >
                          <button
                            type="button"
                            className={`w-full truncate text-left underline text-[11px] leading-none ${theme.label}`}
                            onClick={() => {
                              const id = action.ActionAttribute?.BatchCommandSearchId ?? null;
                              if (!id) return;
                              setPopupSearchEditorId(Number(id));
                            }}
                          >
                            {(() => {
                              const id = action.ActionAttribute?.BatchCommandSearchId ?? null;
                              if (!id) return '(Select)';
                              const sid = String(id);
                              const fromList = allSearchList.find((x: any) => String(x?.Id ?? '') === sid);
                              if (fromList) return `${normalizeDisplay(fromList)} (${sid})`;
                              return batchSearchDisplayCache[sid] ?? sid;
                            })()}
                          </button>
                        </div>

                        <button
                          type="button"
                          className={`w-7 h-7 border rounded-none ${theme.inputBox} text-[11px] leading-none flex items-center justify-center`}
                          title="Select Search"
                          onClick={async () => {
                            try {
                              await ensureSearchListLoaded();
                            } catch (e: any) {
                              showError(e?.message || 'Failed to load search list');
                            }
                            setIsSearchPickerOpen(true);
                          }}
                        >
                          <i className="fa-solid fa-chevron-down text-[10px]" aria-hidden />
                        </button>

                        {!!action.ActionAttribute?.BatchCommandSearchId ? (
                          <button
                            type="button"
                            className={`w-7 h-7 border border-l-0 rounded-r-[4px] ${theme.inputBox} text-[11px] leading-none flex items-center justify-center`}
                            title="Search Filter Value Mapping"
                            onClick={() => {
                              const id = action.ActionAttribute?.BatchCommandSearchId ?? null;
                              if (!id) return;
                              openBatchSearchCriteriaMappingPopup(Number(id));
                            }}
                          >
                            <i className="fa-solid fa-filter text-[10px]" aria-hidden />
                          </button>
                        ) : (
                          <div className={`w-7 h-7 border border-l-0 rounded-r-[4px] ${theme.mainContentSection}`} />
                        )}
                      </div>
                    </div>
                  </div>

                  {!!action.ActionAttribute?.BatchCommandSearchId ? (
                    <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
                      <label className={`text-xs ${theme.label}`}>Iteration Loop Key View Field</label>
                      <select
                        className={`w-full max-w-72 min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
                        value={action.ActionAttribute?.BatchCommandSourceViewFieldId ?? ''}
                        onFocus={async () => {
                          const id = action.ActionAttribute?.BatchCommandSearchId ?? null;
                          await loadSearchViewFieldsForBatch(id ? Number(id) : null);
                        }}
                        onChange={(e) => {
                          action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
                          const v = e.target.value;
                          action.ActionAttribute.BatchCommandSourceViewFieldId = v ? Number(v) : null;
                          onMarkChange();
                        }}
                      >
                        <option value="">(Select)</option>
                        {searchViewFieldOptions.map((f) => (
                          <option key={String(f.Id)} value={String(f.Id)}>
                            {f.Display}
                          </option>
                        ))}
                      </select>
                    </div>
                  ) : null}
                </>
              ) : null}

              {Number(action.ActionAttribute?.BatchCommandSourceFromType ?? 1) === Number(batchSourceFromEnum?.ChildUnit ?? 3) ? (
                <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
                  <label className={`text-xs ${theme.label}`}>Iteration Task Source Unit</label>
                  <select
                    className={`w-full max-w-72 min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
                    value={action.ActionAttribute?.ForeachLoopSourceUnitId ?? ''}
                    onChange={(e) => {
                      action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
                      const v = e.target.value;
                      action.ActionAttribute.ForeachLoopSourceUnitId = v ? Number(v) : null;
                      onMarkChange();
                    }}
                  >
                    <option value="">(Select)</option>
                    {(hierarchy?.AppTransactionUnitList ?? []).map((u: any) => (
                      <option key={String(u?.Id)} value={u?.Id}>
                        {u?.UnitDisplayName ?? u?.DisplayName ?? u?.UnitName ?? u?.Id}
                      </option>
                    ))}
                  </select>
                </div>
              ) : null}

              <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-start gap-2 py-1">
                <label className={`text-xs ${theme.label} pt-1.5`}>Loop Key Meaning</label>
                <div className="flex flex-col gap-1 min-w-0">
                  <select
                    className={`w-full max-w-xl min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
                    value={
                      action.ActionAttribute?.IsBatchLoopKeyAsRecordId === false
                        ? 'parameter'
                        : 'transactionRId'
                    }
                    onChange={(e) => {
                      action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
                      // null/true = KEY is Transaction RID (load existing); false = KEY is [IterationKey] only
                      action.ActionAttribute.IsBatchLoopKeyAsRecordId =
                        e.target.value === 'parameter' ? false : true;
                      onMarkChange();
                    }}
                    title="Whether the loop key is the child data modelroot primary key"
                  >
                    <option value="transactionRId">
                      Data model root primary key — load existing child form by KEY
                    </option>
                    <option value="parameter">
                      Parameter only — [IterationKey] for formula/SQL; External child opens as new record
                    </option>
                  </select>
                  <span className={`text-[11px] ${theme.label}`}>
                    {action.ActionAttribute?.IsBatchLoopKeyAsRecordId === false
                      ? 'Use for assigning KEY in formula or query token, e.g. [ProductReferenceId]=[IterationKey]. Do not treat KEY as root primary key.'
                      : 'Use when KEY is the child Data Model root primary key and the record already exists.'}
                  </span>
                </div>
              </div>
            </div>
          ) : null}
      </div>

      {/* --- Batch pickers/popups --- */}
      {isDataSetPickerOpen && (
        <PopupModalOverlay className="p-4" onBackdropClick={() => setIsDataSetPickerOpen(false)}>
          <div
            className={`flex max-h-[75vh] w-full max-w-lg flex-col overflow-hidden rounded-md border shadow-lg ${theme.mainContentSection}`}
            onClick={(e) => e.stopPropagation()}
          >
            <div className={`flex shrink-0 items-center justify-between border-b px-3 py-2 ${theme.mainContentSection}`}>
              <span className={`text-sm font-semibold ${theme.title}`}>Select dataset</span>
              <button
                type="button"
                onClick={() => setIsDataSetPickerOpen(false)}
                className={`px-2 py-1 text-lg leading-none rounded-[4px] ${theme.button_default}`}
                aria-label="Close"
              >
                &times;
              </button>
            </div>
            <div className="p-2 flex items-center gap-2">
              <input
                type="text"
                autoComplete="off"
                value={dataSetPickerFilter}
                onChange={(e) => setDataSetPickerFilter(e.target.value)}
                placeholder="Filter..."
                className={`w-1 flex-auto h-7 px-2 text-xs border ${theme.inputBox}`}
              />
            </div>
            <div className="min-h-0 flex-auto overflow-auto">
              {dataSetPickerList.map((ds: any) => (
                <button
                  key={String(ds?.Id ?? '')}
                  type="button"
                  className={`w-full text-left px-3 py-2 text-xs hover:opacity-90 ${theme.mainContentSection}`}
                  onClick={() => {
                    const id = ds?.Id ? Number(ds.Id) : null;
                    if (!id) return;
                    setIsDataSetPickerOpen(false);
                    void applyBatchDataSetSelection(id, ds);
                  }}
                  onMouseEnter={() => setDataSetPickerPreviewId(ds?.Id ? Number(ds.Id) : null)}
                >
                  {normalizeDisplay(ds)} ({String(ds?.Id ?? '')})
                </button>
              ))}
            </div>
            {!!dataSetPickerPreviewId && (
              <div className="border-t p-2 text-xs">
                <span className={`${theme.label}`}>Preview: {dataSetPickerPreviewId}</span>
              </div>
            )}
          </div>
        </PopupModalOverlay>
      )}

      {isSearchPickerOpen && (
        <PopupModalOverlay onBackdropClick={() => setIsSearchPickerOpen(false)}>
          <div
            className={`flex max-h-[75vh] w-full max-w-lg flex-col overflow-hidden rounded-md border shadow-lg ${theme.mainContentSection}`}
            onClick={(e) => e.stopPropagation()}
          >
            <div className={`flex shrink-0 items-center justify-between border-b px-3 py-2 ${theme.mainContentSection}`}>
              <span className={`text-sm font-semibold ${theme.title}`}>Select search</span>
              <button
                type="button"
                onClick={() => setIsSearchPickerOpen(false)}
                className={`px-2 py-1 text-lg leading-none rounded-[4px] ${theme.button_default}`}
                aria-label="Close"
              >
                &times;
              </button>
            </div>
            <div className="p-2 flex items-center gap-2">
              <input
                type="text"
                autoComplete="off"
                value={searchPickerFilter}
                onChange={(e) => setSearchPickerFilter(e.target.value)}
                placeholder="Filter..."
                className={`w-1 flex-auto h-7 px-2 text-xs border ${theme.inputBox}`}
              />
            </div>
            <div className="min-h-0 flex-auto overflow-auto">
              {searchPickerList.map((s: any) => (
                <button
                  key={String(s?.Id ?? '')}
                  type="button"
                  className={`w-full text-left px-3 py-2 text-xs hover:opacity-90 ${theme.mainContentSection}`}
                  onClick={() => {
                    const id = s?.Id ? Number(s.Id) : null;
                    if (!id) return;
                    action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
                    action.ActionAttribute.BatchCommandSearchId = id;
                    action.ActionAttribute.BatchCommandSourceViewFieldId = null;
                    setBatchSearchDisplayCache((prev) => ({ ...prev, [String(id)]: `${normalizeDisplay(s)} (${id})` }));
                    setIsSearchPickerOpen(false);
                    onMarkChange();
                  }}
                >
                  {normalizeDisplay(s)} ({String(s?.Id ?? '')})
                </button>
              ))}
            </div>
          </div>
        </PopupModalOverlay>
      )}

      {popupDatasetEditorId != null && (
        <EmbeddedLinkedPopupFrame
          title={`Dataset: ${popupDatasetEditorId}`}
          toolbarTrailing={
            <button type="button" className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`} onClick={() => setPopupDatasetEditorId(null)}>
              Close
            </button>
          }
        >
          <DataSetEditor
            ignoreRouteParam
            dataSetId={popupDatasetEditorId}
            onClose={() => {
              const id = action.ActionAttribute?.BatchCommandDataSetId ?? popupDatasetEditorId;
              setPopupDatasetEditorId(null);
              // Dataset may have changed — invalidate cache and reload once.
              if (id) {
                delete dataSetColumnsCacheRef.current[String(id)];
                void loadDataSetColumnsForBatch(Number(id), { force: true, quiet: true });
              }
            }}
          />
        </EmbeddedLinkedPopupFrame>
      )}

      {isCreateDatasetOpen && (
        <EmbeddedLinkedPopupFrame
          title="Create DataSet"
          toolbarTrailing={
            <button
              type="button"
              className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`}
              onClick={() => setIsCreateDatasetOpen(false)}
            >
              Close
            </button>
          }
        >
          <DataSetEditor
            ignoreRouteParam
            dataSetId={null}
            queryType={1}
            dataSourceRegisterId={
              hierarchy?.DataSourceFrom != null
                ? Number(hierarchy.DataSourceFrom)
                : hierarchy?.dataSourceFrom != null
                  ? Number(hierarchy.dataSourceFrom)
                  : null
            }
            initialName={
              String(action?.DisplayName ?? action?.Name ?? action?.ActionName ?? '').trim() || 'New Dataset'
            }
            onConfirmAndClose={async (saved: any) => {
              const id = saved?.Id != null ? Number(saved.Id) : null;
              setIsCreateDatasetOpen(false);
              if (id != null && Number.isFinite(id)) {
                await applyBatchDataSetSelection(id, saved);
              }
            }}
            onClose={() => setIsCreateDatasetOpen(false)}
            onSave={() => {
              // Keep popup open on normal Save; only Save & Close assigns + closes.
            }}
          />
        </EmbeddedLinkedPopupFrame>
      )}

      {popupSearchEditorId != null && (
        <EmbeddedLinkedPopupFrame
          title={`Search: ${popupSearchEditorId}`}
          toolbarTrailing={
            <button type="button" className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`} onClick={() => setPopupSearchEditorId(null)}>
              Close
            </button>
          }
        >
          <SearchEditor ignoreRouteParam searchId={popupSearchEditorId} onClose={() => setPopupSearchEditorId(null)} />
        </EmbeddedLinkedPopupFrame>
      )}

      {isBatchSearchCriteriaMappingOpen && (
        <PopupModalOverlay className="p-4">
          <div
            className={`flex h-[400px] w-[600px] max-w-[95vw] flex-col overflow-hidden rounded-md border shadow-lg ${theme.mainContentSection}`}
            onClick={(e) => e.stopPropagation()}
          >
            <div className={`flex shrink-0 items-center justify-between border-b px-3 py-2 ${theme.mainContentSection}`}>
              <div className={`text-sm font-semibold ${theme.title}`}>Search Filter Value Mapping</div>
              <button
                type="button"
                onClick={() => setIsBatchSearchCriteriaMappingOpen(false)}
                className={`px-2 py-1 text-xs rounded-[4px] ${theme.button_default}`}
                aria-label="Close"
              >
                <i className="fa-solid fa-xmark" aria-hidden />
              </button>
            </div>

            <div className="min-h-0 flex-auto p-3 overflow-hidden">
              <div className="h-full w-full overflow-hidden">
                <FlexGrid
                  itemsSource={batchSearchCriteriaMappingCV}
                  allowAddNew={false}
                  allowDelete={false}
                  autoGenerateColumns={false}
                  headersVisibility="Column"
                  selectionMode="Row"
                  className="w-full h-full"
                >
                  <FlexGridFilter />
                  <FlexGridColumn binding="criteiaId" header="Assign To Search Filter" width={280} isReadOnly={true} dataMap={batchSearchCriteriaDataMap ?? undefined} />
                  <FlexGridColumn binding="transFieldId" header="Assign From Transaction Field" width={290} dataMap={batchSearchTransFieldDataMap ?? undefined} />
                </FlexGrid>
              </div>
            </div>

            <div className={`shrink-0 border-t px-3 py-2 flex items-center gap-2 ${theme.mainContentSection}`}>
              <button type="button" className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`} onClick={applyBatchSearchCriteriaMapping}>
                <i className="fa-solid fa-floppy-disk mr-1" aria-hidden />
                Apply
              </button>
              <button
                type="button"
                className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`}
                onClick={() => setIsBatchSearchCriteriaMappingOpen(false)}
              >
                Cancel
              </button>
            </div>
          </div>
        </PopupModalOverlay>
      )}
    </>
  );
}

