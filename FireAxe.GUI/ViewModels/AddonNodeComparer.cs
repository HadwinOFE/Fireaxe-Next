using System;
using System.Collections.Generic;
using System.Linq;

namespace FireAxe.ViewModels;

public class AddonNodeComparer : IComparer<AddonNode>
{
    public AddonNodeComparer(AddonNodeSortMethod sortMethod, bool isAscendingOrder)
    {
        SortMethod = sortMethod;
        IsAscendingOrder = isAscendingOrder;
    }

    public AddonNodeSortMethod SortMethod { get; }

    public bool IsAscendingOrder { get; }

    public int Compare(AddonNode? x, AddonNode? y)
    {
        if (x == null && y == null)
        {
            return 0;
        }
        if (x != null && y == null)
        {
            return 1;
        }
        if (x == null && y != null)
        {
            return -1;
        }

        int result = SortMethod switch
        {
            AddonNodeSortMethod.Name => x!.Name.CompareTo(y!.Name),
            AddonNodeSortMethod.EnableState => GetEnableState(x!).CompareTo(GetEnableState(y!)),
            AddonNodeSortMethod.Priority => x!.Priority.CompareTo(y!.Priority),
            AddonNodeSortMethod.PriorityInHierarchy => x!.PriorityInHierarchy.CompareTo(y!.PriorityInHierarchy),
            AddonNodeSortMethod.ProblemCount => x!.Problems.Count.CompareTo(y!.Problems.Count),
            AddonNodeSortMethod.Tag => CompareTags(x!, y!),
            AddonNodeSortMethod.FileSize => x!.FileSize.GetValueOrDefault(0).CompareTo(y!.FileSize.GetValueOrDefault(0)),
            AddonNodeSortMethod.CreationTime => x!.CreationTime.CompareTo(y!.CreationTime),
            _ => 0
        };

        if (!IsAscendingOrder)
        {
            result = -result;
        }

        return result;

        int GetEnableState(AddonNode node)
        {
            if (node.IsEnabled)
            {
                if (node.IsEnabledInHierarchy)
                {
                    return 0;
                }
                else
                {
                    return 1;
                }
            }
            else
            {
                return 2;
            }
        }

        int CompareTags(AddonNode x, AddonNode y)
        {
            var tags1 = x.TagsInHierarchy.Order().ToArray();
            var tags2 = y.TagsInHierarchy.Order().ToArray();
            int result = tags1.Length.CompareTo(tags2.Length);
            if (result != 0) return result;

            for (int i = 0; i < tags1.Length; i++)
            {
                result = tags1[i].CompareTo(tags2[i]);
                if (result != 0) return result;
            }
            return 0;
        }
    }
}
