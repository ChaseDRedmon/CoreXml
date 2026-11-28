// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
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
        public void Validate(OperationDescription operationDescription)
        {
            if (operationDescription == null) throw new ArgumentNullException(nameof(operationDescription));
            ValidateHeaders(operationDescription);
        }

        public void AddBindingParameters(OperationDescription operationDescription, BindingParameterCollection bindingParameters)
        {
            // No binding parameters are required.
        }

        public void ApplyDispatchBehavior(OperationDescription description, DispatchOperation dispatch)
        {
            if (description == null) throw new ArgumentNullException(nameof(description));
            if (dispatch == null) throw new ArgumentNullException(nameof(dispatch));

            ValidateHeaders(description);
            var (isRpc, isEncoded) = GetFormat(description);
            dispatch.Formatter = new StxOperationFormatter(description, isRpc, isEncoded);
            dispatch.DeserializeRequest = true;
            dispatch.SerializeReply = true;
        }

        public void ApplyClientBehavior(OperationDescription description, ClientOperation proxy)
        {
            if (description == null) throw new ArgumentNullException(nameof(description));
            if (proxy == null) throw new ArgumentNullException(nameof(proxy));

            ValidateHeaders(description);
            var (isRpc, isEncoded) = GetFormat(description);
            proxy.Formatter = new StxOperationFormatter(description, isRpc, isEncoded);
            proxy.SerializeRequest = true;
            proxy.DeserializeReply = true;
        }

        // Only headers with default mustUnderstand/actor/relay settings are supported.
        // Silently dropping a declared setting would change the SOAP contract, so fail clearly.
        private static void ValidateHeaders(OperationDescription description)
        {
            foreach (MessageDescription message in description.Messages)
            {
                foreach (MessageHeaderDescription header in message.Headers)
                {
                    if (header.MustUnderstand || header.Relay || (header.Actor != null && header.Actor.Length > 0))
                    {
                        throw new NotSupportedException(
                            $"The STX CoreWCF adapter does not support the '{header.Name}' header with non-default " +
                            $"mustUnderstand/actor/relay settings. Use the stock formatter for such headers.");
                    }
                }
            }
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
