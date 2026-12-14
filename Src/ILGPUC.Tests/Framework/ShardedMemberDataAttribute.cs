// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ShardedMemberDataAttribute.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;
using Xunit.Sdk;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Marks a class that derives from a class of sharded theories as one shard of
/// the cases of <see cref="ShardedMemberDataAttribute"/>.
/// </summary>
/// <param name="index">The index of the shard.</param>
/// <param name="count">The number of shards.</param>
[AttributeUsage(AttributeTargets.Class)]
public sealed class TestShardAttribute(int index, int count) : Attribute
{
    /// <summary>
    /// Returns the index of the shard.
    /// </summary>
    public int Index { get; } = index;

    /// <summary>
    /// Returns the number of shards.
    /// </summary>
    public int Count { get; } = count;
}

/// <summary>
/// Provides the rows of a member like <see cref="MemberDataAttribute"/> does, but
/// only the rows whose index modulo the number of shards is the index of the shard
/// that the test class is marked with by <see cref="TestShardAttribute"/>. xUnit
/// runs the cases of a class one after another, so the shards of a class that
/// derives from the class of the theories run in parallel.
/// </summary>
/// <param name="memberName">The name of the member that provides the rows.</param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ShardedMemberDataAttribute(string memberName)
    : MemberDataAttributeBase(memberName, [])
{
    /// <summary>
    /// Returns the rows of the shard of the test class.
    /// </summary>
    public override IEnumerable<object[]> GetData(MethodInfo testMethod)
    {
        var shard = testMethod.ReflectedType?.GetCustomAttribute<TestShardAttribute>()
            ?? throw new InvalidOperationException(
                $"{testMethod.ReflectedType} is not marked as a test shard");
        return base.GetData(testMethod)
            .Where((_, index) => index % shard.Count == shard.Index);
    }

    /// <inheritdoc/>
    protected override object[]? ConvertDataItem(MethodInfo testMethod, object? item) =>
        item switch
        {
            null => null,
            object[] row => row,
            _ => throw new ArgumentException(
                $"Property {MemberName} on {MemberType ?? testMethod.DeclaringType} " +
                "yielded an item that is not an object[]"),
        };
}
