import React from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import { TableUpsertSqlSection } from './TableUpsertSqlSection';
import { getCommandTypeTaxonomyFlatOptions } from '../../transactionCommandTypeTaxonomy';

jest.mock('../../../../redux/hooks/useTheme', () => ({ useTheme: () => ({ theme: { inputBox: '' } }) }));

test('binds both inputs and an editable output, including an explicit iteration KEY', () => {
  const action: any = { ActionType: 89 };
  const fields = [
    { Id: 10, DataBaseFieldName: 'Json', ControlType: 4, DataType: 16 },
    { Id: 20, DataBaseFieldName: 'Sql', ControlType: 4, DataType: 16, DataRetrieveType: 1 },
    { Id: 30, DataBaseFieldName: 'Key', ControlType: 2, IsPrimaryKey: true },
    { Id: 40, DataBaseFieldName: 'Computed', ControlType: 4, IsReadonly: true },
    { Id: 50, DataBaseFieldName: 'External', ControlType: 4, DataRetrieveType: 2 },
    { Id: 60, DataBaseFieldName: 'Query', ControlType: 4, DataRetrieveType: 4 },
  ];
  const changed = jest.fn();
  const view = render(<TableUpsertSqlSection action={action} fields={fields} onMarkChange={changed} />);
  const update = () => view.rerender(<TableUpsertSqlSection action={action} fields={fields} onMarkChange={changed} />);
  fireEvent.change(screen.getByLabelText('Table name'), { target: { value: 'dbo.Customer' } }); update();
  fireEvent.change(screen.getByLabelText('JSON array field'), { target: { value: '10' } }); update();
  fireEvent.change(screen.getByLabelText('SQL output field'), { target: { value: '20' } }); update();
  expect(action.ActionAttribute.TableUpsertSql).toEqual({ TableNameInput: { Source: 'constant', Value: 'dbo.Customer' },
    JsonArrayInput: { Source: 'field', FieldId: 10 }, ResultFieldId: 20 });
  const output = screen.getByLabelText('SQL output field');
  expect(output.querySelector('option[value="20"]')).not.toBeNull();
  expect(output.querySelector('option[value="30"]')).toBeNull();
  expect(output.querySelector('option[value="40"]')).toBeNull();
  expect(output.querySelector('option[value="50"]')).toBeNull();
  expect(output.querySelector('option[value="60"]')).toBeNull();
  fireEvent.change(screen.getByLabelText('Table name source'), { target: { value: 'iterationKey' } }); update();
  expect(action.ActionAttribute.TableUpsertSql.TableNameInput.Source).toBe('iterationKey');
  expect(screen.queryByLabelText('Table name')).toBeNull();
  expect(changed).toHaveBeenCalledTimes(4);
});

test('offers the exact new command name in Workflow and MasterDetail pickers', () => {
  for (const context of ['workflowEmbedded', 'masterDetail'] as const) {
    expect(getCommandTypeTaxonomyFlatOptions(context)).toContainEqual({ Id: 89, Display: 'Generate Table Upsert SQL From Json Array' });
  }
});
