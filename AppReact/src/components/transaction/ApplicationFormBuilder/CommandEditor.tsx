import { CallAiAgentSection } from './CommandEditorPart/CallAiAgentSection';
import { PromptAiLlmSection } from './CommandEditorPart/PromptAiLlmSection';
import { TableUpsertSqlSection } from './CommandEditorPart/TableUpsertSqlSection';
import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { useTheme } from '../../../redux/hooks/useTheme';
import { useErrorMessage } from '../../../redux/hooks/useErrorMessage';
import { useEnumValues } from '../../../hooks/useEnumDictionary';
import { CommandBasicOptions } from './CommandEditorPart/CommandBasicOptions';
import { CommandStatusLog } from './CommandEditorPart/CommandStatusLog';
import { CommandExecutionResultDisplay } from './CommandEditorPart/CommandExecutionResultDisplay';
import { PrintFromMessageTemplateSection } from './CommandEditorPart/PrintFromMessageTemplateSection';
import { OpenLinkedSearchSection } from './CommandEditorPart/OpenLinkedSearchSection';
import { BatchCommandSettingSection } from './CommandEditorPart/BatchCommandSettingSection';
import { IterationChildMappingSection } from './CommandEditorPart/IterationChildMappingSection';
import { SqlStatementSection } from './CommandEditorPart/SqlStatementSection';
import { NoteSection } from './CommandEditorPart/NoteSection';
import { IntegrationConfigSection } from './CommandEditorPart/IntegrationConfigSection';
import { PluginWebApiCallSection } from './CommandEditorPart/PluginWebApiCallSection';
import { ExternalMethodMasterDetailSection } from './CommandEditorPart/ExternalMethodMasterDetailSection';
import { CallApiOperationSection } from './CommandEditorPart/CallApiOperationSection';
import { OperationFileAndImportSection } from './CommandEditorPart/OperationFileAndImportSection';
import { ExecuteDataTransferSection } from './CommandEditorPart/ExecuteDataTransferSection';
import { QuickCreateUserSection } from './CommandEditorPart/QuickCreateUserSection';
import { CommandFormulaSection } from './CommandEditorPart/CommandFormulaSection';
import { GenerateMatrixSection } from './CommandEditorPart/GenerateMatrixSection';
import { NotificationExpressionSection } from './CommandEditorPart/NotificationExpressionSection';
import { MessageLinkCommandsSection } from './CommandEditorPart/MessageLinkCommandsSection';
import { CompositionCommandSection } from './CommandEditorPart/CompositionCommandSection';
import { ExecDataModelAllFormulaSection } from './CommandEditorPart/ExecDataModelAllFormulaSection';
import { LinkTargetSettingSection } from './CommandEditorPart/LinkTargetSettingSection';
import { CollapsibleSection } from './CommandEditorPart/CollapsibleSection';
import { AiActionConfigSection } from './CommandEditorPart/AiActionConfigSection';
import { buildChildGridFieldGroups } from './CommandEditorPart/sqlQueryBuilderTokens';
import {
  commandEditorItemNoun,
  type CommandEditorHostContext,
} from './commandEditorContext';
import {
  resolveCommandTypeTaxonomyContext,
  type CommandTypeTaxonomyContext,
} from '../transactionCommandTypeTaxonomy';
import { getTransactionCommandActionTypeDisplay } from '../transactionCommandActionTypes';
import { CommandHelpModal } from './CommandHelpModal';
import { buildCommandHelpAskPrompt } from './commandHelpPrompts';
import { useAlertConfirm } from '../../common/AlertConfirmProvider';

type OperationTypeOption = { Id: any; Display: string };

const SECTION_STATE_STORAGE_KEY = 'appai.transactionCommandEditor.sections.collapsed.v1';

export function CommandEditor(props: {
  transactionId: number | null;
  applicationId: string | null;
  hierarchy: any;
  currentEditAction: any | null;
  operationTypeOptions: OperationTypeOption[];
  rootLevelTransFieldLookUpList: any[];
  rootLevelConditionTransFieldLookUpList: any[];
  rootLevelSwitchConditionTransFieldLookUpList: any[];
  transactionFieldLookUpList: any[];
  rootLevelAllFieldLookUpList: any[];
  onMarkChange: () => void;
  onRefreshGridCell: () => void;
  onFlowOrderChanged: () => void;
  onSelectChildCommand?: (commandId: number) => void;
  onCommandAdded?: (commandDto: any) => void;
  /** When true (child-command popup), editor fills popup width instead of master-detail panel width. */
  embeddedPopup?: boolean;
  /** applicationFormBuilder = Transaction Command Mgt; workflowAutomation = Workflow Automation Editor right panel. */
  hostContext?: CommandEditorHostContext;
  /** Workflow parameter transaction — enables Global Fields token keypad (Angular rootWorkflowTransactionData). */
  rootWorkflowTransactionData?: any | null;
  globalTransFieldLookUpList?: any[];
  /** Workflow external command: parent bumps after in-place action edits to refresh controlled fields */
  renderRevision?: number;
  /** Open Data Model Operation help focused on Operation Types. */
  onOpenTypeHelp?: () => void;
  /** Extra classes on the editor shell (e.g. flush next to a resize splitter). */
  panelClassName?: string;
  /** Bumped on Refresh / reload — child DDLs (e.g. Data Transfer Setting) re-fetch. */
  listReloadToken?: number | string | null;
  /** Bumped only when hierarchy reloads from DB — remount Call API response mapping editor. */
  mappingReloadToken?: number | string | null;
  /** After child popup Apply — keep command edit cache aligned with the applied command. */
  onStashAppliedCommand?: (command: any) => void;
  /** True when the parent composition task has IsBatchCommand (Iteration Main Loop). */
  parentIsIterationMainLoop?: boolean;
}) {
  const { theme } = useTheme();
  const { showError } = useErrorMessage();
  const { showAlert } = useAlertConfirm();
  const validationResultPrefEnum = useEnumValues('EmAppValidationResultPreference');
  const commandLoggingPrefEnum = useEnumValues('EmAppCommandLoggingPreference');

  const {
    transactionId,
    applicationId,
    hierarchy,
    currentEditAction,
    operationTypeOptions,
    rootLevelTransFieldLookUpList,
    rootLevelConditionTransFieldLookUpList,
    rootLevelSwitchConditionTransFieldLookUpList,
    transactionFieldLookUpList,
    rootLevelAllFieldLookUpList,
    onMarkChange,
    onRefreshGridCell,
    onFlowOrderChanged,
    onSelectChildCommand,
    onCommandAdded,
    embeddedPopup = false,
    hostContext = 'applicationFormBuilder',
    rootWorkflowTransactionData = null,
    globalTransFieldLookUpList = [],
    renderRevision: _renderRevision,
    onOpenTypeHelp,
    panelClassName = '',
    onStashAppliedCommand,
    parentIsIterationMainLoop = false,
  } = props;

  const [localHelpOpen, setLocalHelpOpen] = useState(false);
  const openTypeHelp = useCallback(() => {
    if (onOpenTypeHelp) {
      onOpenTypeHelp();
      return;
    }
    setLocalHelpOpen(true);
  }, [onOpenTypeHelp]);

  const [collapsedBySectionId, setCollapsedBySectionId] = useState<Record<string, boolean>>(() => {
    try {
      const raw = localStorage.getItem(SECTION_STATE_STORAGE_KEY);
      if (!raw) return {};
      const obj = JSON.parse(raw);
      return obj && typeof obj === 'object' ? (obj as Record<string, boolean>) : {};
    } catch {
      return {};
    }
  });

  useEffect(() => {
    try {
      localStorage.setItem(SECTION_STATE_STORAGE_KEY, JSON.stringify(collapsedBySectionId));
    } catch {
      // ignore
    }
  }, [collapsedBySectionId]);

  const toggleSection = useCallback((sectionId: string) => {
    setCollapsedBySectionId((prev) => ({ ...prev, [sectionId]: !prev?.[sectionId] }));
  }, []);

  const childGridFieldGroups = useMemo(
    () => buildChildGridFieldGroups(hierarchy, transactionFieldLookUpList),
    [hierarchy, transactionFieldLookUpList],
  );

  const taxonomyContext: CommandTypeTaxonomyContext = useMemo(
    () =>
      resolveCommandTypeTaxonomyContext(hierarchy?.TransactionOrganizedType ?? null, {
        workflowEmbedded: hostContext === 'workflowAutomation',
      }),
    [hierarchy?.TransactionOrganizedType, hostContext]
  );

  const currentActionType = Number(currentEditAction?.ActionType);
  const showNotificationExpression = [60, 61, 62, 63].includes(currentActionType);
  // Runtime only appends Message Link HTML for Partner (62); hide for Email (61).
  const showMessageLinkCommands = currentActionType === 62;

  // (ActionType 74: Print From Message Template) moved into CommandEditorPart/PrintFromMessageTemplateSection

  // (ActionType 53: OpenLinkedSearch) moved into CommandEditorPart/OpenLinkedSearchSection

  // (SQL Statement / Query Builder) moved into CommandEditorPart/SqlStatementSection
  // (Batch Command Setting) moved into CommandEditorPart/BatchCommandSettingSection

  const shellWidthClass =
    embeddedPopup || hostContext === 'workflowAutomation'
      ? 'w-full max-w-full min-w-0 min-h-0 h-full'
      : 'w-1 min-w-[280px] flex-auto min-w-0 min-h-0 h-full';

  const localAskPrompt = buildCommandHelpAskPrompt(currentEditAction?.ActionType);
  const itemNoun = commandEditorItemNoun(hostContext);

  return (
    <>
    <div className={`${shellWidthClass} flex flex-col border rounded overflow-hidden ${theme.mainContentSection} ${panelClassName}`}>
      <div className={`text-xs font-semibold px-3 py-2 shrink-0 border-b ${theme.mainContentSection} ${theme.title}`}>Current Edit {itemNoun}</div>
      <div className="min-h-0 flex-auto overflow-auto px-5 py-5">
        {!currentEditAction && <p className={`text-sm ${theme.label}`}>Select a {itemNoun.toLowerCase()} from the list.</p>}

        {currentEditAction && (
          <div className="flex flex-col gap-3">
            <CollapsibleSection
              sectionId="basic"
              title={`${itemNoun} Basic Options`}
              collapsed={!!collapsedBySectionId['basic']}
              onToggle={toggleSection}
            >
              <CommandBasicOptions
                action={currentEditAction}
                taxonomyContext={taxonomyContext}
                rootLevelConditionTransFieldLookUpList={rootLevelConditionTransFieldLookUpList}
                hostContext={hostContext}
                onMarkChange={onMarkChange}
                onRefreshGridCell={onRefreshGridCell}
                onFlowOrderChanged={onFlowOrderChanged}
                onOpenTypeHelp={openTypeHelp}
              />
            </CollapsibleSection>

            <CollapsibleSection
              sectionId="statusLog"
              title={`${itemNoun} Status Log`}
              collapsed={!!collapsedBySectionId['statusLog']}
              onToggle={toggleSection}
            >
              <CommandStatusLog action={currentEditAction} commandLoggingPrefEnum={commandLoggingPrefEnum} onMarkChange={onMarkChange} />
            </CollapsibleSection>

            <CollapsibleSection
              sectionId="executionResult"
              title={`${itemNoun} Execution Result Display`}
              collapsed={!!collapsedBySectionId['executionResult']}
              onToggle={toggleSection}
            >
              <CommandExecutionResultDisplay
                action={currentEditAction}
                validationResultPrefEnum={validationResultPrefEnum}
                onMarkChange={onMarkChange}
              />
            </CollapsibleSection>

            {parentIsIterationMainLoop ? (
              <CollapsibleSection
                sectionId="iterationChildMapping"
                title="Iteration Child Mapping"
                collapsed={!!collapsedBySectionId['iterationChildMapping']}
                onToggle={toggleSection}
              >
                <IterationChildMappingSection
                  hierarchy={hierarchy}
                  action={currentEditAction}
                  rootLevelTransFieldLookUpList={rootLevelTransFieldLookUpList}
                  onMarkChange={onMarkChange}
                />
              </CollapsibleSection>
            ) : null}

            <CollapsibleSection
              sectionId="batch"
              title="Iteration Main Loop Setting"
              collapsed={!!collapsedBySectionId['batch']}
              onToggle={toggleSection}
            >
              <BatchCommandSettingSection
                hierarchy={hierarchy}
                action={currentEditAction}
                rootLevelAllFieldLookUpList={rootLevelAllFieldLookUpList}
                onMarkChange={onMarkChange}
              />
            </CollapsibleSection>

            {Number(currentEditAction.ActionType) === 89 ? (
              <CollapsibleSection sectionId="tableUpsertSql" title="Generate Table Upsert SQL From Json Array" collapsed={!!collapsedBySectionId['tableUpsertSql']} onToggle={toggleSection}>
                <TableUpsertSqlSection action={currentEditAction} fields={rootLevelTransFieldLookUpList} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 88 ? (
              <CollapsibleSection sectionId="promptAiLlm" title="Prompt AI LLM" collapsed={!!collapsedBySectionId['promptAiLlm']} onToggle={toggleSection}>
                <PromptAiLlmSection action={currentEditAction} fields={rootLevelTransFieldLookUpList} transactionId={Number(hierarchy?.Id ?? currentEditAction.CommandTransactionId ?? 0)} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 87 ? (
              <CollapsibleSection sectionId="callAiAgent" title="Call Local AI Agent" collapsed={!!collapsedBySectionId['callAiAgent']} onToggle={toggleSection}>
                <CallAiAgentSection action={currentEditAction} fields={rootLevelTransFieldLookUpList} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 42 ? (
              <CollapsibleSection
                sectionId="sql"
                title="SQL Statement"
                collapsed={!!collapsedBySectionId['sql']}
                onToggle={toggleSection}
              >
                <SqlStatementSection
                  hierarchy={hierarchy}
                  action={currentEditAction}
                  rootLevelTransFieldLookUpList={rootLevelTransFieldLookUpList}
                  childGridFieldGroups={childGridFieldGroups}
                  globalTransFieldLookUpList={globalTransFieldLookUpList}
                  rootFieldSectionTitle={
                    rootWorkflowTransactionData ? 'Current Form Root Level Fields' : 'Form Root Level Fields'
                  }
                  onMarkChange={onMarkChange}
                />
              </CollapsibleSection>
            ) : null}

            {[83, 84, 85, 86].includes(Number(currentEditAction.ActionType)) ? (
              <CollapsibleSection
                sectionId="integrationConfig"
                title="Integration Config (JSON)"
                collapsed={!!collapsedBySectionId['integrationConfig']}
                onToggle={toggleSection}
              >
                <IntegrationConfigSection action={currentEditAction} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 59 ? (
              <CollapsibleSection
                sectionId="callApiOperation"
                title="Call API Operation"
                collapsed={!!collapsedBySectionId['callApiOperation']}
                onToggle={toggleSection}
              >
                <CallApiOperationSection
                  transactionId={transactionId}
                  hierarchy={hierarchy}
                  action={currentEditAction}
                  onMarkChange={onMarkChange}
                  mappingReloadToken={props.mappingReloadToken}
                />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 40 ? (
              <CollapsibleSection
                sectionId="pluginWebApiCall"
                title="Call Plugin Web Api"
                collapsed={!!collapsedBySectionId['pluginWebApiCall']}
                onToggle={toggleSection}
              >
                <PluginWebApiCallSection action={currentEditAction} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 38 ? (
              <CollapsibleSection
                sectionId="externalMethodMasterDetail"
                title="External Method MasterDetail"
                collapsed={!!collapsedBySectionId['externalMethodMasterDetail']}
                onToggle={toggleSection}
              >
                <ExternalMethodMasterDetailSection action={currentEditAction} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {[66, 67, 68, 71, 72, 73, 76, 77, 81, 82].includes(Number(currentEditAction.ActionType)) ? (
              <CollapsibleSection
                sectionId="fileAndImport"
                title="File / Import Settings"
                collapsed={!!collapsedBySectionId['fileAndImport']}
                onToggle={toggleSection}
              >
                <OperationFileAndImportSection
                  action={currentEditAction}
                  onMarkChange={onMarkChange}
                  rootLevelTransFieldLookUpList={rootLevelTransFieldLookUpList}
                  parentIsIterationMainLoop={parentIsIterationMainLoop}
                />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 43 ? (
              <CollapsibleSection
                sectionId="executeDataTransfer"
                title="Execute Data Transfer"
                collapsed={!!collapsedBySectionId['executeDataTransfer']}
                onToggle={toggleSection}
              >
                <ExecuteDataTransferSection
                  action={currentEditAction}
                  transactionId={transactionId}
                  onMarkChange={onMarkChange}
                  listReloadToken={props.listReloadToken}
                />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 70 ? (
              <CollapsibleSection
                sectionId="quickCreateUser"
                title="Create User"
                collapsed={!!collapsedBySectionId['quickCreateUser']}
                onToggle={toggleSection}
              >
                <QuickCreateUserSection action={currentEditAction} rootLevelTransFieldLookUpList={rootLevelTransFieldLookUpList} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 57 ? (
              <CollapsibleSection
                sectionId="commandFormula"
                title="Execute Commnad Formula"
                collapsed={!!collapsedBySectionId['commandFormula']}
                onToggle={toggleSection}
              >
                <CommandFormulaSection action={currentEditAction} rootLevelAllFieldLookUpList={rootLevelAllFieldLookUpList} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 46 ? (
              <CollapsibleSection
                sectionId="generateMatrix"
                title="Generate Matrix"
                collapsed={!!collapsedBySectionId['generateMatrix']}
                onToggle={toggleSection}
              >
                <GenerateMatrixSection action={currentEditAction} hierarchy={hierarchy} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 44 ? (
              <CollapsibleSection
                sectionId="execAllFormulas"
                title="Exec DataModel All Formula"
                collapsed={!!collapsedBySectionId['execAllFormulas']}
                onToggle={toggleSection}
              >
                <ExecDataModelAllFormulaSection
                  action={currentEditAction}
                  applicationId={applicationId}
                  transactionId={transactionId}
                  transactionType={hierarchy?.TransactionOrganizedType ?? null}
                  transactionName={hierarchy?.TransactionName ?? null}
                />
              </CollapsibleSection>
            ) : null}

            {showNotificationExpression ? (
              <CollapsibleSection
                sectionId="notificationExpression"
                title="Notification Message"
                collapsed={!!collapsedBySectionId['notificationExpression']}
                onToggle={toggleSection}
              >
                <NotificationExpressionSection
                  action={currentEditAction}
                  hierarchy={hierarchy}
                  transactionId={transactionId}
                  transactionFieldLookUpList={transactionFieldLookUpList}
                  rootLevelTransFieldLookUpList={rootLevelTransFieldLookUpList}
                  childGridFieldGroups={childGridFieldGroups}
                  globalTransFieldLookUpList={globalTransFieldLookUpList}
                  rootFieldSectionTitle={rootWorkflowTransactionData ? 'Current Form Fields' : 'Form Fields'}
                  onMarkChange={onMarkChange}
                />
              </CollapsibleSection>
            ) : null}

            {showMessageLinkCommands ? (
              <CollapsibleSection
                sectionId="messageLinkCommands"
                title="Message Link Operations"
                collapsed={!!collapsedBySectionId['messageLinkCommands']}
                onToggle={toggleSection}
              >
                <MessageLinkCommandsSection
                  action={currentEditAction}
                  hierarchy={hierarchy}
                  transactionId={transactionId}
                  applicationId={applicationId}
                  transactionName={hierarchy?.TransactionName ?? null}
                  rootLevelTransFieldLookUpList={rootLevelTransFieldLookUpList}
                  rootLevelConditionTransFieldLookUpList={rootLevelConditionTransFieldLookUpList}
                  rootLevelSwitchConditionTransFieldLookUpList={rootLevelSwitchConditionTransFieldLookUpList}
                  transactionFieldLookUpList={transactionFieldLookUpList}
                  rootLevelAllFieldLookUpList={rootLevelAllFieldLookUpList}
                  operationTypeOptions={operationTypeOptions}
                  onMarkChange={onMarkChange}
                  onCommandAdded={onCommandAdded}
                  onStashAppliedCommand={onStashAppliedCommand}
                />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 200 ? (
              <CollapsibleSection
                sectionId="composition"
                title={`Composition ${itemNoun}`}
                collapsed={!!collapsedBySectionId['composition']}
                onToggle={toggleSection}
              >
                <CompositionCommandSection
                  action={currentEditAction}
                  hierarchy={hierarchy}
                  applicationId={applicationId}
                  transactionId={transactionId}
                  transactionName={hierarchy?.TransactionName ?? null}
                  rootLevelSwitchConditionTransFieldLookUpList={rootLevelSwitchConditionTransFieldLookUpList}
                  rootLevelTransFieldLookUpList={rootLevelTransFieldLookUpList}
                  rootLevelConditionTransFieldLookUpList={rootLevelConditionTransFieldLookUpList}
                  transactionFieldLookUpList={transactionFieldLookUpList}
                  rootLevelAllFieldLookUpList={rootLevelAllFieldLookUpList}
                  operationTypeOptions={operationTypeOptions}
                  hostContext={hostContext}
                  onMarkChange={onMarkChange}
                  onCommandAdded={onCommandAdded}
                  onStashAppliedCommand={onStashAppliedCommand}
                />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 53 ? (
              <CollapsibleSection
                sectionId="openLinkedSearch"
                title="Navigate To Search"
                collapsed={!!collapsedBySectionId['openLinkedSearch']}
                onToggle={toggleSection}
              >
                <OpenLinkedSearchSection hierarchy={hierarchy} action={currentEditAction} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 56 ? (
              <CollapsibleSection
                sectionId="aiAction"
                title="AI Action Configuration"
                collapsed={!!collapsedBySectionId['aiAction']}
                onToggle={toggleSection}
              >
                <AiActionConfigSection
                  action={currentEditAction}
                  hierarchy={hierarchy}
                  onMarkChange={onMarkChange}
                />
              </CollapsibleSection>
            ) : null}

            {[51, 55].includes(Number(currentEditAction.ActionType)) ? (
              <CollapsibleSection
                sectionId="linkTarget"
                title="Link Target Setting"
                collapsed={!!collapsedBySectionId['linkTarget']}
                onToggle={toggleSection}
              >
                <LinkTargetSettingSection action={currentEditAction} onMarkChange={onMarkChange} />
              </CollapsibleSection>
            ) : null}

            {Number(currentEditAction.ActionType) === 74 ? (
              <CollapsibleSection
                sectionId="messageTemplate"
                title="Message Template"
                collapsed={!!collapsedBySectionId['messageTemplate']}
                onToggle={toggleSection}
              >
                <PrintFromMessageTemplateSection
                  transactionId={transactionId}
                  hierarchy={hierarchy}
                  action={currentEditAction}
                  onMarkChange={onMarkChange}
                />
              </CollapsibleSection>
            ) : null}

            <CollapsibleSection
              sectionId="notes"
              title="Notes"
              collapsed={!!collapsedBySectionId['notes']}
              onToggle={toggleSection}
            >
              <NoteSection action={currentEditAction} onMarkChange={onMarkChange} />
            </CollapsibleSection>
          </div>
        )}
      </div>

    </div>
    {!onOpenTypeHelp ? (
      <CommandHelpModal
        open={localHelpOpen}
        initialSection={
          getTransactionCommandActionTypeDisplay(currentEditAction?.ActionType) ||
          'Configure by Operation Type'
        }
        onClose={() => setLocalHelpOpen(false)}
        askPrompt={localAskPrompt}
        onAskConfigurator={async (prompt) => {
          try {
            await navigator.clipboard.writeText(prompt);
            await showAlert(
              'Prefab prompt copied to the clipboard.\n\nPaste it into the Configurator chat.',
              { title: 'Ask Configurator' }
            );
          } catch {
            await showAlert(prompt, { title: 'Ask Configurator — copy this prompt' });
          }
        }}
      />
    ) : null}
    </>
  );
}

