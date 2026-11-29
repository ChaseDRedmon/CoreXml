// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Description;
using CoreWCF.Dispatcher;

namespace System.Text.Xml.CoreWCF
{
    /// <summary>
    /// Operation-level opt-in that serializes the body and header of the XMLSerializer
    /// message format with System.Text.Xml.
    /// </summary>
    /// <remarks>
    /// Apply this attribute to an operation method to use the STX serializer for that
    /// operation. CoreWCF discovers IOperationBehavior attributes on the operation method
    /// (not on the contract), so it is applied per operation. The operation must also use
    /// the XML serializer format (<see cref="XmlSerializerFormatAttribute"/>). Only headers
    /// with default mustUnderstand/actor/relay settings are supported; contracts declaring
    /// non-default settings are rejected when the behavior is applied.
    /// </remarks>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class UseSystemTextXmlAttribute : Attribute, IOperationBehavior
    {
        // CoreWCF instantiates the behavior once per operation, so the operations it
        // configures are recorded in a static registry. This lets a caller (or a test) observe,
        // after the host starts, exactly which operations the adapter took over and the
        // formatter it assigned to each.
        private static readonly object _appliedLock = new object();
        private static readonly List<DispatchOperation> _appliedOperations = new List<DispatchOperation>();

        internal static IReadOnlyList<DispatchOperation> ConfiguredOperations
        {
            get
            {
                lock (_appliedLock)
                {
                    return _appliedOperations.ToList();
                }
            }
        }

        internal static void ClearConfiguredOperations()
        {
            lock (_appliedLock)
            {
                _appliedOperations.Clear();
            }
        }

        public void Validate(OperationDescription operationDescription)
        {
            if (operationDescription == null) throw new ArgumentNullException(nameof(operationDescription));
            ValidateOperation(operationDescription);
        }

        public void AddBindingParameters(OperationDescription operationDescription, BindingParameterCollection bindingParameters)
        {
            // No binding parameters are required.
        }

        public void ApplyDispatchBehavior(OperationDescription description, DispatchOperation dispatch)
        {
            if (description == null) throw new ArgumentNullException(nameof(description));
            if (dispatch == null) throw new ArgumentNullException(nameof(dispatch));

            ValidateOperation(description);
            var (isRpc, isEncoded) = GetFormat(description);
            dispatch.Formatter = new StxOperationFormatter(description, isRpc, isEncoded);
            dispatch.DeserializeRequest = true;
            dispatch.SerializeReply = true;
            lock (_appliedLock)
            {
                _appliedOperations.Add(dispatch);
            }
        }

        public void ApplyClientBehavior(OperationDescription description, ClientOperation proxy)
        {
            if (description == null) throw new ArgumentNullException(nameof(description));
            if (proxy == null) throw new ArgumentNullException(nameof(proxy));

            ValidateOperation(description);
            var (isRpc, isEncoded) = GetFormat(description);
            proxy.Formatter = new StxOperationFormatter(description, isRpc, isEncoded);
            proxy.SerializeRequest = true;
            proxy.DeserializeReply = true;
        }

        // Validates that the operation's body parts and headers are within the set of
        // layouts the adapter supports. Unsupported layouts are rejected at startup so
        // the adapter never silently drops or mis-serializes them.
        private static void ValidateOperation(OperationDescription description)
        {
            foreach (MessageDescription message in description.Messages)
            {
                ValidateBody(message);
                ValidateHeaders(message);
            }
        }

        // Body parts must be single (not repeated/collection) and must not be char: BCL
        // writes the char code point while System.Text.Xml writes the character, so a
        // char part cannot be serialized wire-compatibly by this adapter.
        private static void ValidateBody(MessageDescription message)
        {
            if (message.Body.ReturnValue != null)
            {
                ValidatePart("return value", message.Body.ReturnValue);
            }
            foreach (MessagePartDescription part in message.Body.Parts)
            {
                ValidatePart(part.Name, part);
            }
        }

        private static void ValidatePart(string name, MessagePartDescription part)
        {
            if (part.Multiple)
            {
                throw new NotSupportedException(
                    $"The STX CoreWCF adapter does not support the repeated body part '{name}'.");
            }
            if (IsCharType(part.Type))
            {
                throw new NotSupportedException(
                    $"The STX CoreWCF adapter does not support the char body part '{name}': BCL and " +
                    "System.Text.Xml serialize char differently (code point vs character).");
            }
        }

        // Headers must have default mustUnderstand/actor/relay settings, must not be
        // repeated or a catch-all collection, and must not be char. Silently dropping a
        // declared setting would change the SOAP contract, so fail clearly.
        private static void ValidateHeaders(MessageDescription message)
        {
            foreach (MessageHeaderDescription header in message.Headers)
            {
                if (header.Multiple)
                {
                    throw new NotSupportedException(
                        $"The STX CoreWCF adapter does not support the repeated or catch-all header '{header.Name}'.");
                }
                if (header.MustUnderstand || header.Relay || (header.Actor != null && header.Actor.Length > 0))
                {
                    throw new NotSupportedException(
                        $"The STX CoreWCF adapter does not support the '{header.Name}' header with non-default " +
                        $"mustUnderstand/actor/relay settings. Use the stock formatter for such headers.");
                }
                if (IsCharType(header.Type))
                {
                    throw new NotSupportedException(
                        $"The STX CoreWCF adapter does not support the char header '{header.Name}': BCL and " +
                        "System.Text.Xml serialize char differently (code point vs character).");
                }
            }
        }

        private static bool IsCharType(Type type)
        {
            return type == typeof(char) || Nullable.GetUnderlyingType(type) == typeof(char);
        }

        private static (bool IsRpc, bool IsEncoded) GetFormat(OperationDescription description)
        {
            XmlSerializerFormatAttribute attr = null;
            if (description.SyncMethod != null)
            {
                attr = description.SyncMethod.GetCustomAttribute<XmlSerializerFormatAttribute>();
            }
            if (attr == null && description.DeclaringContract?.ContractType != null)
            {
                attr = description.DeclaringContract.ContractType.GetCustomAttribute<XmlSerializerFormatAttribute>();
            }
            if (attr == null)
            {
                throw new InvalidOperationException(
                    $"The STX CoreWCF adapter requires the operation to use the XML serializer format " +
                    $"([XmlSerializerFormat]) on '{description.Name}'.");
            }

            bool isRpc = attr.Style == OperationFormatStyle.Rpc;
            bool isEncoded = attr.Use == OperationFormatUse.Encoded;
            return (isRpc, isEncoded);
        }
    }
}
