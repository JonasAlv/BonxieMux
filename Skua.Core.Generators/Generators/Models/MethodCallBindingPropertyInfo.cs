using Skua.Core.Generators.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.Core.Generators.Models;

public sealed record MethodCallBindingPropertyInfo(
    string MethodName,
    string NewMethodName,
    string ReturnTypeString,
    bool ReturnsVoid,
    bool IsNullable,
    string MethodParams,
    string[] MethodParamNames,
    string MethodBody,
    MethodCallBindingValues Values)
{
    /// <summary>
    /// An <see cref="IEqualityComparer{T}"/> implementation for <see cref="MethodCallBindingPropertyInfo"/>.
    /// </summary>
    public sealed class Comparer : Comparer<MethodCallBindingPropertyInfo, Comparer>
    {
        /// <inheritdoc/>
        public override void AddToHashCode(ref HashCode hashCode, MethodCallBindingPropertyInfo obj)
        {
            hashCode.Add(obj.MethodName);
            hashCode.Add(obj.NewMethodName);
            hashCode.Add(obj.ReturnTypeString);
            hashCode.Add(obj.ReturnsVoid);
            hashCode.Add(obj.IsNullable);
            hashCode.Add(obj.MethodParams);
            foreach (string paramName in obj.MethodParamNames)
                hashCode.Add(paramName);
            hashCode.Add(obj.MethodBody);
            hashCode.Add(obj.Values);
        }

        /// <inheritdoc/>
        public override bool AreEqual(MethodCallBindingPropertyInfo x, MethodCallBindingPropertyInfo y)
        {
            return
                x.MethodName == y.MethodName &&
                x.NewMethodName == y.NewMethodName &&
                x.ReturnTypeString == y.ReturnTypeString &&
                x.ReturnsVoid == y.ReturnsVoid &&
                x.IsNullable == y.IsNullable &&
                x.MethodParams == y.MethodParams &&
                x.MethodParamNames.SequenceEqual(y.MethodParamNames) &&
                x.MethodBody == y.MethodBody &&
                x.Values == y.Values;
        }
    }
}