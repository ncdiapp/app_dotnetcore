/** Angular parity: transactionFormDataTransferSettingEditorCtrl.js (FromDataModelToApi mapping). */

export type TransactionFieldLookup = {
  Id: number;
  Display: string;
  ShortDisplay: string;
  Display2: string;
  UnitId: number;
};

export type ApiParamMappingRow = {
  targetApiParamName: string;
  SourceFiledId: number | null;
};

/**
 * Unit order for field DDLs: Root → Root Sibling → Child (depth-first under each).
 * Matches Angular Data Transfer mapping picker hierarchy.
 */
export function collectUnitsInHierarchyOrder(unitList: any[] | null | undefined): any[] {
  const list = Array.isArray(unitList) ? unitList : [];
  const roots: any[] = [];
  const siblings: any[] = [];
  const topOthers: any[] = [];

  list.forEach((u) => {
    if (!u) return;
    if (u.IsMasterSiblingUnit) siblings.push(u);
    else if (u.ParentTransactionUnitId == null || u.ParentTransactionUnitId === undefined) roots.push(u);
    else topOthers.push(u);
  });

  const out: any[] = [];
  const seen = new Set<number>();

  const pushUnit = (u: any) => {
    if (!u || u.Id == null) return;
    const id = Number(u.Id);
    if (seen.has(id)) return;
    seen.add(id);
    out.push(u);
  };

  const visitChildren = (u: any) => {
    (u?.Children || []).forEach((c: any) => {
      pushUnit(c);
      visitChildren(c);
    });
  };

  // 1) Root unit(s)
  roots.forEach((u) => pushUnit(u));
  // 2) Root sibling units
  siblings.forEach((u) => pushUnit(u));
  // 3) Children under root, then under siblings (depth-first)
  roots.forEach((u) => visitChildren(u));
  siblings.forEach((u) => visitChildren(u));
  // Leftovers (flat lists that already include children at top level)
  topOthers.forEach((u) => {
    pushUnit(u);
    visitChildren(u);
  });

  return out;
}

export function buildSourceTransactionFieldLookups(srcTransactionData: any): {
  allSrcTransactionFieldList: TransactionFieldLookup[];
  allSrcTransactionInputParamList: { Id: string; Display: string }[];
  unitList: any[];
} {
  const allSrcTransactionFieldList: TransactionFieldLookup[] = [];
  const allSrcTransactionInputParamList: { Id: string; Display: string }[] = [];
  const rawUnitList = srcTransactionData?.AppTransactionUnitList || [];
  const unitList = collectUnitsInHierarchyOrder(rawUnitList);

  unitList.forEach((unit: any) => {
    (unit.AppTransactionFieldList || []).forEach((field: any) => {
      const shortDisplay = field.DataBaseFieldName || field.DisplayName || '';
      allSrcTransactionFieldList.push({
        Id: field.Id,
        Display: `${unit.UnitDisplayName} : ${shortDisplay}`,
        ShortDisplay: shortDisplay,
        Display2: `${shortDisplay} (${unit.UnitDisplayName})`,
        UnitId: unit.Id,
      });
    });
  });

  (srcTransactionData?.ApiInputParameterList || []).forEach((apiInputParam: string) => {
    if (apiInputParam) {
      allSrcTransactionInputParamList.push({ Id: apiInputParam, Display: apiInputParam });
    }
  });

  return { allSrcTransactionFieldList, allSrcTransactionInputParamList, unitList };
}

function findMappingByInputParamName(mappingData: any[], paramName: string) {
  return mappingData.find((x) => x.Name === paramName) ?? null;
}

function isBlankTargetFieldFlag(value: any): boolean {
  return value === true || value === 1 || value === '1' || value === 'true';
}

/**
 * Schema root AbsolutePath is "" (InitApiNodeAbolutePath). Persist/runtime use "$" (JSONPath root)
 * so object/array → text-field maps can be saved and applied.
 */
export function resolveResponseJsonPath(absolutePath: string | null | undefined): string {
  const path = String(absolutePath ?? '').trim();
  return path || '$';
}

function responseJsonPathsMatch(storedPath: string, nodeAbsolutePath: string): boolean {
  const a = resolveResponseJsonPath(storedPath);
  const b = resolveResponseJsonPath(nodeAbsolutePath);
  return a === b;
}

function findMappingByJsonPath(mappingData: any[], jsonPropertyPathName: string, isResponseMapping: boolean) {
  const wantResponse = !!isResponseMapping;
  const path = String(jsonPropertyPathName || '');
  return (
    mappingData.find((x) => {
      const rowPath = String(x?.JsonPropertyPathName ?? x?.jsonPropertyPathName ?? '');
      const rowIsResponse = isBlankTargetFieldFlag(x?.IsBlankTargetField ?? x?.isBlankTargetField);
      if (rowIsResponse !== wantResponse) return false;
      if (wantResponse) return responseJsonPathsMatch(rowPath, path);
      return rowPath === path;
    }) ?? null
  );
}

function processTreeNodeMappings(
  nodeDto: any,
  mappingData: any[],
  isResponseMapping: boolean,
  hasSrcApiInputParams: boolean,
  isRootNode = false,
) {
  // After Publish: allow Object/Array nodes (whole JSON string → text field).
  // Before Publish: leaf properties only (payloadRowEditable parity).
  if ((!nodeDto.IsArray && !nodeDto.IsObject) || isResponseMapping) {
    const rawPath = String(nodeDto.AbsolutePath ?? '').trim();
    // Only the true root node maps empty AbsolutePath → "$"; root-array child wrappers
    // also have AbsolutePath === "" and must not duplicate the root "$" mapping.
    const pathKey = isResponseMapping
      ? rawPath || (isRootNode ? '$' : '')
      : rawPath;
    if (pathKey) {
      nodeDto.TargetFiledId = null;
      const existing = findMappingByJsonPath(
        mappingData,
        isResponseMapping ? pathKey : pathKey,
        isResponseMapping,
      );
      if (existing) {
        if (isResponseMapping) {
          nodeDto.TargetFiledId = existing.TargetFiledId || null;
          nodeDto.SourceFiledId = existing.SourceFiledId || null;
        } else {
          nodeDto.SourceFiledId = existing.SourceFiledId || null;
        }
        if (hasSrcApiInputParams) {
          nodeDto.mapToInputParam = existing.Name || '';
        }
      }
    }
  }
  if (nodeDto.Children) {
    nodeDto.Children.forEach((child: any) =>
      processTreeNodeMappings(child, mappingData, isResponseMapping, hasSrcApiInputParams, false),
    );
  }
}

export function buildFromDataModelToApiMappingState(settingData: any, srcTransactionData: any) {
  const fromSaveAs = Array.isArray(settingData.AppTransactionSaveAsMappingList)
    ? settingData.AppTransactionSaveAsMappingList
    : [];
  // Fallback if SaveAs list missing but retrieve split lists are present.
  const fromApiResponse = Array.isArray(settingData.ApiResponseMappingList)
    ? settingData.ApiResponseMappingList
    : [];
  const fromPayload = Array.isArray(settingData.DataTransferMappingList)
    ? settingData.DataTransferMappingList
    : [];
  const orgMappings = (fromSaveAs.length ? fromSaveAs : [...fromPayload, ...fromApiResponse]) as any[];
  settingData.orgAppTransactionSaveAsMappingList = orgMappings;

  const nameMappings = orgMappings.filter((m) => m.Name);
  const payloadMappings = orgMappings.filter((m) => !isBlankTargetFieldFlag(m.IsBlankTargetField ?? m.isBlankTargetField));
  const responseMappings = orgMappings.filter((m) => isBlankTargetFieldFlag(m.IsBlankTargetField ?? m.isBlankTargetField));

  const targetApiParamMappingList: ApiParamMappingRow[] = [];
  (settingData.TargetApiInputParameterList || []).forEach((paramName: string) => {
    if (!paramName) return;
    const existing = findMappingByInputParamName(nameMappings, paramName);
    targetApiParamMappingList.push({
      targetApiParamName: paramName,
      SourceFiledId: existing?.SourceFiledId ?? null,
    });
  });

  const hasSrcApiInputParams = (srcTransactionData?.ApiInputParameterList || []).length > 0;
  const payloadRoots = settingData.TargetApiPayloadDataStructure
    ? JSON.parse(JSON.stringify(settingData.TargetApiPayloadDataStructure))
    : null;
  const responseRoots = settingData.TargetApiResponseDataStructure
    ? JSON.parse(JSON.stringify(settingData.TargetApiResponseDataStructure))
    : null;

  if (payloadRoots) {
    payloadRoots.forEach((node: any) => processTreeNodeMappings(node, payloadMappings, false, hasSrcApiInputParams));
  }
  if (responseRoots) {
    responseRoots.forEach((node: any) => processTreeNodeMappings(node, responseMappings, true, hasSrcApiInputParams, true));
  }

  return { targetApiParamMappingList, payloadRoots, responseRoots, hasSrcApiInputParams };
}

function prepareSaveProcessOneNode(
  nodeDto: any,
  settingData: any,
  srcTransactionId: number,
  isResponseMapping: boolean,
  isRootNode = false,
) {
  if ((!nodeDto.IsArray && !nodeDto.IsObject) || isResponseMapping) {
    const rawPath = String(nodeDto.AbsolutePath ?? '').trim();
    const jsonPath = isResponseMapping
      ? rawPath || (isRootNode ? '$' : '')
      : rawPath;
    // Response root AbsolutePath is "" — still save as "$" when TargetFiledId is set.
    if (jsonPath) {
      if (
        (nodeDto.SourceFiledId || nodeDto.TargetFiledId || nodeDto.mapToInputParam) &&
        !(isResponseMapping && nodeDto.SourceFiledId && !nodeDto.TargetFiledId)
      ) {
        // Name is only for mapToInputParam (rebuilds RootPrimaryKeyValue). Never invent a
        // display name here — a Name + "$"/object path would shove the whole JSON into TransactionRId.
        settingData.AppTransactionSaveAsMappingList.push({
          MappingUnitId: null,
          SourceFiledId: nodeDto.SourceFiledId || null,
          TargetFiledId: nodeDto.TargetFiledId || null,
          IsBlankTargetField: isResponseMapping || false,
          TransactionId: srcTransactionId,
          JsonPropertyPathName: jsonPath,
          Name: nodeDto.mapToInputParam || '',
        });
      }
    }
  }
  if (nodeDto.Children) {
    nodeDto.Children.forEach((child: any) =>
      prepareSaveProcessOneNode(child, settingData, srcTransactionId, isResponseMapping, false),
    );
  }
}

export function prepareFromDataModelToApiSavePayload(
  settingData: any,
  srcTransactionId: number,
  targetApiParamMappingList: ApiParamMappingRow[],
  payloadRoots: any[] | null,
  responseRoots: any[] | null,
) {
  const toSave = { ...settingData, AppTransactionSaveAsMappingList: [] as any[] };

  targetApiParamMappingList.forEach((paramMapping) => {
    if (paramMapping.SourceFiledId) {
      toSave.AppTransactionSaveAsMappingList.push({
        MappingUnitId: null,
        SourceFiledId: paramMapping.SourceFiledId || null,
        TargetFiledId: null,
        IsBlankTargetField: false,
        TransactionId: srcTransactionId,
        JsonPropertyPathName: '',
        Name: paramMapping.targetApiParamName || '',
      });
    }
  });

  if (payloadRoots) {
    payloadRoots.forEach((node) => prepareSaveProcessOneNode(node, toSave, srcTransactionId, false));
  }
  if (responseRoots) {
    responseRoots.forEach((node) => prepareSaveProcessOneNode(node, toSave, srcTransactionId, true, true));
  }

  return toSave;
}

export function buildIntegrationApiOperationDict(integrationSettingList: any[]) {
  const dict: Record<number, any> = {};
  (integrationSettingList || []).forEach((integrationSettingDto) => {
    const params =
      integrationSettingDto.AppIntergrationSettingParameterList ||
      integrationSettingDto.AppIntegrationSettingParameterList ||
      [];
    params.forEach((apiOperationDto: any) => {
      apiOperationDto.actionDisplay = integrationSettingDto.Name
        ? `${integrationSettingDto.Name} . ${apiOperationDto.ActionCode}`
        : apiOperationDto.ActionCode;
      dict[apiOperationDto.Id] = apiOperationDto;
    });
  });
  return dict;
}
