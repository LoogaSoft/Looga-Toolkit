using System;
using UnityEngine;

namespace LoogaSoft.Inspector.Runtime
{
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class TableListAttribute : PropertyAttribute, ILoogaAttribute
    {
        public readonly string[] columns;
        public readonly bool allowAddRemove;

        public TableListAttribute(params string[] columns)
            : this(true, columns)
        {
        }

        public TableListAttribute(bool allowAddRemove, params string[] columns)
            : base(applyToCollection: true)
        {
            this.columns = columns;
            this.allowAddRemove = allowAddRemove;
        }
    }
}
