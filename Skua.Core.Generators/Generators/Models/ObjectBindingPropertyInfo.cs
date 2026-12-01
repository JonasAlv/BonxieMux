using Skua.Core.Generators.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.Core.Generators.Models;

public sealed record ObjectBindingPropertyInfo(
    string FieldName,
    string PropertyName,
    string PropertyType,
    bool IsNullable,
    bool NotifyProp,
    ObjectBindingValues Values)
{
    /// <summary>
    /// An <see cref="IEqualityComparer{T}"/> implementation for <see cref="ObjectBindingPropertyInfo"/>.
    /// </summary>
    public sealed class Comparer : Comparer<ObjectBindingPropertyInfo, Comparer>
    {
        /// <inheritdoc/>
        public override void AddToHashCode(ref HashCode hashCode, ObjectBindingPropertyInfo obj)
        {
            hashCode.Add(obj.FieldName);
            hashCode.Add(obj.PropertyName);
            hashCode.Add(obj.PropertyType);
            hashCode.Add(obj.IsNullable);
            hashCode.Add(obj.NotifyProp);
            foreach (string path in obj.Values.Paths)
                hashCode.Add(path);
            hashCode.Add(obj.Values.Get);
            hashCode.Add(obj.Values.Set);
            hashCode.Add(obj.Values.Select);
            hashCode.Add(obj.Values.RequireNotNull);
            hashCode.Add(obj.Values.Default);
            hashCode.Add(obj.Values.IsStatic);
            hashCode.Add(obj.Values.HasSetter);
        }

        /// <inheritdoc/>
        public override bool AreEqual(ObjectBindingPropertyInfo x, ObjectBindingPropertyInfo y)
        {
            return
                x.FieldName == y.FieldName &&
                x.PropertyName == y.PropertyName &&
                x.PropertyType == y.PropertyType &&
                x.IsNullable == y.IsNullable &&
                x.NotifyProp == y.NotifyProp &&
                x.Values.Paths.SequenceEqual(y.Values.Paths) &&
                (x.Values with { Paths = y.Values.Paths }) == y.Values;
        }
    }
}