using System;
using System.Collections.Generic;
using System.Linq;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>
    /// Builds the real executable task tree (root -> edges, in execution order) on the server so the model never
    /// has to infer structure from a flat command list. Commands that no reachable edge references are reported
    /// separately as orphans (a real chat showed an unreferenced command being described as a root child).
    /// Pure: external Transactions come from the supplied resolver. Does not touch the cached DTOs.
    /// </summary>
    public static class WorkflowTreeBuilder
    {
        public sealed class TreeResult
        {
            public JObject Tree { get; init; }
            public List<int> OrphanCommandIds { get; init; } = new List<int>();
            public int NodeCount { get; init; }
            public bool Truncated { get; init; }
        }

        private const int MaxDepth = 16;
        private const int MaxNodes = 200;

        public static TreeResult Build(
            IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            Func<int, IReadOnlyList<AppProjectWorkFlowActionExDto>> externalCommands = null)
        {
            commands ??= Array.Empty<AppProjectWorkFlowActionExDto>();
            var root = commands.FirstOrDefault(c => c.ActionAttribute != null && c.ActionAttribute.IsWorkflowRootCommand);
            var referenced = new HashSet<int>();
            int nodes = 0;
            bool truncated = false;

            JObject tree = null;
            if (root != null)
            {
                referenced.Add(Id(root));
                tree = Node(root, null, 0, commands, 0, externalCommands, new List<(int, int)>(), referenced, ref nodes, ref truncated);
            }

            // When the tree was cut off, "not referenced" would be unreliable: report no orphans rather than wrong ones.
            var orphans = truncated || root == null
                ? new List<int>()
                : commands.Select(Id).Where(id => !referenced.Contains(id)).OrderBy(id => id).ToList();
            return new TreeResult { Tree = tree, OrphanCommandIds = orphans, NodeCount = nodes, Truncated = truncated };
        }

        private static JObject Node(
            AppProjectWorkFlowActionExDto cmd,
            ChildTransactionCommandDto edge,
            int owner,
            IReadOnlyList<AppProjectWorkFlowActionExDto> ownerCommands,
            int depth,
            Func<int, IReadOnlyList<AppProjectWorkFlowActionExDto>> externalCommands,
            List<(int owner, int cmd)> path,
            HashSet<int> referenced,
            ref int nodes,
            ref bool truncated)
        {
            nodes++;
            var node = new JObject
            {
                ["commandId"] = Id(cmd),
                ["name"] = cmd.Name,
                ["actionType"] = cmd.ActionType
            };
            if (owner != 0) node["ownerTransactionId"] = owner;
            if (edge != null)
            {
                node["sort"] = edge.Sort;
                if (edge.IsSkip) node["skip"] = true;
                if (edge.IsGoToNextCommandWithError == true) node["continueOnError"] = true;
                if (edge.PredictValue.HasValue) node["predictValue"] = edge.PredictValue;
                if (string.IsNullOrEmpty(edge.CommandDisplay)) node["emptyDisplay"] = true; // executor will skip it
            }

            if (cmd.ActionType != WorkflowContractCatalog.CompositionActionType) return node;
            var edges = cmd.ActionAttribute?.ChildActionList;
            if (edges == null || edges.Count == 0) { node["children"] = new JArray(); return node; }

            if (depth >= MaxDepth || nodes >= MaxNodes)
            {
                truncated = true;
                node["childrenOmitted"] = edges.Count;
                return node;
            }

            var key = (owner, Id(cmd));
            path.Add(key);
            var children = new JArray();
            foreach (var e in edges.Where(x => x.CommandId.HasValue).OrderBy(x => x.Sort))
            {
                AppProjectWorkFlowActionExDto child;
                int childOwner;
                IReadOnlyList<AppProjectWorkFlowActionExDto> childList;

                if (e.ExternalTransactionId.HasValue)
                {
                    childOwner = e.ExternalTransactionId.Value;
                    childList = externalCommands?.Invoke(childOwner);
                    child = childList?.FirstOrDefault(c => Id(c) == e.CommandId.Value);
                }
                else
                {
                    childOwner = owner;
                    childList = ownerCommands;
                    child = ownerCommands.FirstOrDefault(c => Id(c) == e.CommandId.Value);
                }

                if (child == null)
                {
                    children.Add(new JObject
                    {
                        ["commandId"] = e.CommandId,
                        ["sort"] = e.Sort,
                        ["unresolved"] = true,
                        ["ownerTransactionId"] = e.ExternalTransactionId
                    });
                    continue;
                }

                if (childOwner == 0) referenced.Add(Id(child));

                if (path.Contains((childOwner, Id(child))))
                {
                    children.Add(new JObject { ["commandId"] = Id(child), ["sort"] = e.Sort, ["cycle"] = true });
                    continue;
                }

                children.Add(Node(child, e, childOwner, childList, depth + 1, externalCommands, path, referenced, ref nodes, ref truncated));
            }
            path.RemoveAt(path.Count - 1);
            node["children"] = children;
            return node;
        }

        private static int Id(AppProjectWorkFlowActionExDto c) => Convert.ToInt32(c.Id);
    }
}
