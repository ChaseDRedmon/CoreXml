// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Xml.Serialization;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Description;
using CoreWCF.Dispatcher;

namespace System.Text.Xml.CoreWCF
{
    /// <summary>
    /// Operation-level opt-in that serializes the body and header of both <see cref="XmlSerializerFormatAttribute"/>
    /// and DataContract (<see cref="DataContractFormatAttribute"/> / default) operations with System.Text.Xml.
    /// </summary>
    /// <remarks>
    /// Apply this attribute to an operation method to use the STX serializer for that
    /// operation. CoreWCF discovers IOperationBehavior attributes on the operation method
    /// (not on the contract), so it is applied per operation. Operations decorated with
    /// <see cref="XmlSerializerFormatAttribute"/> use XML serializer semantics; operations without
    /// it (or decorated with <see cref="DataContractFormatAttribute"/>) use DataContract semantics.
    /// A single application header can declare MustUnderstand, an absolute Actor URI and Relay.
    /// The binding writes Relay only for SOAP 1.2.
    /// </remarks>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class UseSystemTextXmlAttribute : Attribute, IOperationBehavior
    {
        // CoreWCF instantiates the behavior once per operation, so the operations it
        // configures are recorded in a static registry. This lets a caller (or a test) observe,
        // after the host starts, exactly which operations the adapter took over and the
        // formatter it assigned to each. Entries are held weakly: dispatch operations belong
        // to a host, and a disposed host must not keep them (and everything they reference)
        // alive through this static registry. The observation contract is unchanged while a
        // host is running, because its dispatch operations are reachable from it.
        private static readonly System.Threading.Lock _appliedLock = new();
        private static readonly List<WeakReference<DispatchOperation>> _appliedOperations = new List<WeakReference<DispatchOperation>>();

        /// <summary>
        /// Creates the behavior using reflection-backed <see cref="System.Text.Xml"/> serialization.
        /// </summary>
        public UseSystemTextXmlAttribute()
        {
        }

        /// <summary>
        /// Creates the behavior bound to a source-generated or custom <see cref="XmlSerializerContext"/> type.
        /// </summary>
        /// <param name="serializerContextType">
        /// A concrete type deriving from <see cref="XmlSerializerContext"/> that exposes either a
        /// public static <c>Default</c> property or a public parameterless constructor.
        /// </param>
        public UseSystemTextXmlAttribute(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
            Type serializerContextType)
        {
            ArgumentNullException.ThrowIfNull(serializerContextType);
            SerializerContextType = serializerContextType;
        }

        /// <summary>
        /// Optional <see cref="XmlSerializerContext"/> type used to serialize and deserialize
        /// operation body and header parts through source-generated contracts and fast paths.
        /// </summary>
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        public Type SerializerContextType { get; set; }

        /// <summary>
        /// When the operation uses DataContract formatting (no <see cref="XmlSerializerFormatAttribute"/>),
        /// preserves object references for all reference types using <c>z:Id</c>/<c>z:Ref</c> attributes.
        /// Defaults to <see langword="false"/> (preserving only <c>[DataContract(IsReference = true)]</c> types).
        /// </summary>
        public bool PreserveObjectReferences { get; set; }

        /// <summary>
        /// When <see langword="true"/>, replaces CoreWCF's dispatch fault formatter so declared typed
        /// <c>FaultException&lt;TDetail&gt;</c> SOAP 1.1 <c>&lt;detail&gt;</c> and SOAP 1.2 <c>&lt;Detail&gt;</c>
        /// payloads are serialized with <see cref="System.Text.Xml"/>. Defaults to <see langword="false"/>
        /// to preserve stock CoreWCF fault formatting behavior unless explicitly enabled.
        /// </summary>
        public bool FormatFaults { get; set; }

        private static void PruneCollectedLocked()
        {
            for (int i = _appliedOperations.Count - 1; i >= 0; i--)
            {
                if (!_appliedOperations[i].TryGetTarget(out _))
                {
                    _appliedOperations.RemoveAt(i);
                }
            }
        }

        internal static IReadOnlyList<DispatchOperation> ConfiguredOperations
        {
            get
            {
                lock (_appliedLock)
                {
                    PruneCollectedLocked();
                    var live = new List<DispatchOperation>();
                    foreach (WeakReference<DispatchOperation> reference in _appliedOperations)
                    {
                        if (reference.TryGetTarget(out DispatchOperation operation))
                        {
                            live.Add(operation);
                        }
                    }
                    return live;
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

        /// <summary>
        /// Validates that the operation uses a supported literal <see cref="XmlSerializerFormatAttribute"/> layout
        /// and that any configured <see cref="SerializerContextType"/> can be resolved.
        /// </summary>
        /// <param name="operationDescription">The operation description being validated.</param>
        public void Validate(OperationDescription operationDescription)
        {
            ArgumentNullException.ThrowIfNull(operationDescription);
            ValidateOperation(operationDescription);
            _ = ResolveSerializerContext();
        }

        /// <summary>
        /// Passes data at runtime to bindings to support custom behavior. This implementation does not add binding parameters.
        /// </summary>
        /// <param name="operationDescription">The operation description being examined.</param>
        /// <param name="bindingParameters">The collection of binding parameters.</param>
        public void AddBindingParameters(OperationDescription operationDescription, BindingParameterCollection bindingParameters)
        {
            // No binding parameters are required.
        }

        /// <summary>
        /// Attaches the <see cref="System.Text.Xml"/> dispatch message formatter to the operation.
        /// </summary>
        /// <param name="description">The operation description.</param>
        /// <param name="dispatch">The dispatch operation to configure.</param>
        [SuppressMessage("Naming", "CA1725:Parameter names should match base declaration", Justification = "Preserve existing public API parameter names.")]
        public void ApplyDispatchBehavior(OperationDescription description, DispatchOperation dispatch)
        {
            ArgumentNullException.ThrowIfNull(description);
            ArgumentNullException.ThrowIfNull(dispatch);

            // CoreWCF supplies the channel version before binding operation behaviors.
            // An unattached DispatchOperation does not yet have a channel dispatcher.
            if (Equals(dispatch.Parent.ChannelDispatcher?.MessageVersion, MessageVersion.None))
            {
                throw new NotSupportedException(
                    $"'{description.Name}' requires a SOAP envelope. Leave MessageVersion.None endpoints on their binding formatter.");
            }
            ValidateOperation(description);
            XmlSerializerContext serializerContext = ResolveSerializerContext();
            var (isRpc, isEncoded, isDataContract) = GetFormat(description);
            var formatter = new StxOperationFormatter(description, isRpc, isEncoded, serializerContext, isDataContract, PreserveObjectReferences);
            dispatch.Formatter = formatter;
            dispatch.DeserializeRequest = true;
            dispatch.SerializeReply = !description.IsOneWay;
            if (FormatFaults)
            {
                dispatch.FaultFormatter = new StxDispatchFaultFormatter(
                    description,
                    dispatch.FaultFormatter,
                    serializerContext,
                    isDataContract,
                    formatter.DataContractOptions);
            }
            lock (_appliedLock)
            {
                // Prune on registration too: with no production reader of the observation
                // list, repeated channel rebuilds would otherwise grow it without bound.
                PruneCollectedLocked();
                _appliedOperations.Add(new WeakReference<DispatchOperation>(dispatch));
            }
        }

        /// <summary>
        /// Attaches the <see cref="System.Text.Xml"/> client message formatter to the operation.
        /// </summary>
        /// <param name="description">The operation description.</param>
        /// <param name="proxy">The client operation to configure.</param>
        [SuppressMessage("Naming", "CA1725:Parameter names should match base declaration", Justification = "Preserve existing public API parameter names.")]
        public void ApplyClientBehavior(OperationDescription description, ClientOperation proxy)
        {
            ArgumentNullException.ThrowIfNull(description);
            ArgumentNullException.ThrowIfNull(proxy);

            ValidateOperation(description);
            XmlSerializerContext serializerContext = ResolveSerializerContext();
            var (isRpc, isEncoded, isDataContract) = GetFormat(description);
            proxy.Formatter = new StxOperationFormatter(description, isRpc, isEncoded, serializerContext, isDataContract, PreserveObjectReferences);
            proxy.SerializeRequest = true;
            proxy.DeserializeReply = !description.IsOneWay;
        }

        internal XmlSerializerContext ResolveSerializerContext()
        {
            if (SerializerContextType is null)
            {
                return null;
            }

            if (SerializerContextType.IsAbstract
                || SerializerContextType.ContainsGenericParameters
                || !typeof(XmlSerializerContext).IsAssignableFrom(SerializerContextType))
            {
                throw new InvalidOperationException(
                    $"SerializerContextType '{SerializerContextType.FullName}' must be a concrete closed type deriving from '{typeof(XmlSerializerContext).FullName}'.");
            }

            PropertyInfo defaultProperty = SerializerContextType.GetProperty(
                "Default",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            if (defaultProperty is not null
                && defaultProperty.GetMethod is { IsPublic: true }
                && defaultProperty.GetIndexParameters().Length == 0
                && typeof(XmlSerializerContext).IsAssignableFrom(defaultProperty.PropertyType))
            {
                if (defaultProperty.GetValue(null) is XmlSerializerContext defaultContext)
                {
                    return defaultContext;
                }
            }

            ConstructorInfo ctor = SerializerContextType.GetConstructor(Type.EmptyTypes);
            if (ctor is not null)
            {
                return (XmlSerializerContext)ctor.Invoke(null);
            }

            throw new InvalidOperationException(
                $"SerializerContextType '{SerializerContextType.FullName}' must expose a non-null public static Default property or a public parameterless constructor.");
        }

        // Validates that the operation's body parts and headers are within the set of
        // layouts the adapter supports. Unsupported layouts are rejected at startup so
        // the adapter never silently drops or mis-serializes them.
        private static void ValidateOperation(OperationDescription description)
        {
            XmlSerializerFormatAttribute xmlFormat = FindSerializerFormat(description);
            ValidateFormat(xmlFormat, description.Name);
            if (xmlFormat == null)
            {
                ValidateDataContractFormat(FindDataContractFormat(description), description.Name);
            }
            foreach (IOperationBehavior behavior in description.OperationBehaviors)
            {
                if (behavior is XmlSerializerOperationBehavior xml)
                    ValidateFormat(xml.XmlSerializerFormatAttribute, description.Name);
                else if (behavior is DataContractSerializerOperationBehavior dc)
                    ValidateDataContractFormat(dc.DataContractFormatAttribute, description.Name);
            }

            foreach (MessageDescription message in description.Messages)
            {
                ValidateBody(message);
                ValidateHeaders(message);
            }
        }

        private static void ValidateDataContractFormat(DataContractFormatAttribute format, string name)
        {
            if (format?.Style == OperationFormatStyle.Rpc)
                throw new NotSupportedException(
                    $"The STX CoreWCF adapter requires document/literal on '{name}'. Use the stock formatter for RPC.");
        }

        private static void ValidateFormat(XmlSerializerFormatAttribute format, string name)
        {
            if (format?.Use == OperationFormatUse.Encoded)
                throw new NotSupportedException($"The STX CoreWCF adapter does not support encoded use on '{name}'.");
            if (format?.Style == OperationFormatStyle.Rpc)
                throw new NotSupportedException(
                    $"The STX CoreWCF adapter requires document/literal on '{name}'. Use the stock formatter for RPC.");
        }

        private static void ValidateBody(MessageDescription message)
        {
            MessagePartDescription result = message.Body.ReturnValue;
            // A typed message's void return descriptor represents its container.
            bool hasResult = result != null && result.Type != typeof(void);
            int count = message.Body.Parts.Count + (hasResult ? 1 : 0);

            if (hasResult)
                ValidatePart("return value", result, count);
            foreach (MessagePartDescription part in message.Body.Parts)
                ValidatePart(part.Name, part, count);

            if (message.Body.WrapperName == null && count > 1)
                throw new NotSupportedException(
                    "An unwrapped document/literal SOAP body can contain at most one part. Wrap the members in a message contract.");
        }

        private static void ValidatePart(string name, MessagePartDescription part, int count)
        {
            if (part.Multiple)
                throw new NotSupportedException(
                    $"The STX CoreWCF adapter does not support the repeated body part '{name}'.");

            if (typeof(Message).IsAssignableFrom(part.Type))
                throw new NotSupportedException($"Untyped Message part '{name}' requires the stock CoreWCF formatter.");

            // OperationFormatter delegates one exact Stream to CoreWCF's StreamFormatter.
            if (typeof(Stream).IsAssignableFrom(part.Type) && (part.Type != typeof(Stream) || count != 1))
                throw new NotSupportedException($"Stream part '{name}' must use System.IO.Stream as the sole SOAP body part.");
        }

        // The serializer supports one statically declared value per header.
        // Addressing belongs to the binding, and no receiver assumes role/none.
        private static void ValidateHeaders(MessageDescription message)
        {
            foreach (MessageHeaderDescription header in message.Headers)
            {
                if (typeof(Stream).IsAssignableFrom(header.Type) || typeof(Message).IsAssignableFrom(header.Type))
                    throw new NotSupportedException($"SOAP header '{header.Name}' cannot carry a Stream or Message.");
                if (header.Multiple)
                {
                    throw new NotSupportedException(
                        $"The STX CoreWCF adapter does not support the repeated or catch-all header '{header.Name}'.");
                }
                if (header.TypedHeader)
                {
                    throw new NotSupportedException(
                        $"The STX CoreWCF adapter does not support per-instance processing settings on '{header.Name}'.");
                }
                if (!string.IsNullOrEmpty(header.Actor) &&
                    (!Uri.IsWellFormedUriString(header.Actor, UriKind.Absolute) ||
                     string.Equals(header.Actor, "http://www.w3.org/2003/05/soap-envelope/role/none", StringComparison.Ordinal)))
                {
                    throw new NotSupportedException(
                        $"The '{header.Name}' header requires an absolute actor URI for a receiving role.");
                }
                if (header.Namespace is "http://www.w3.org/2005/08/addressing" or "http://schemas.xmlsoap.org/ws/2004/08/addressing")
                {
                    throw new NotSupportedException(
                        $"The '{header.Name}' WS-Addressing header belongs to the binding.");
                }
            }
        }

        // Discovers the operation's [XmlSerializerFormat]. The attribute may sit on the
        // contract or on any of the operation's method shapes: a Task-returning operation
        // has no SyncMethod, and an APM operation carries Begin/End methods, so every
        // method handle is inspected before falling back to the contract type.
        private static XmlSerializerFormatAttribute FindSerializerFormat(OperationDescription description)
        {
            foreach (MethodInfo method in new[] { description.SyncMethod, description.TaskMethod, description.BeginMethod, description.EndMethod })
            {
                if (method != null)
                {
                    XmlSerializerFormatAttribute attr = method.GetCustomAttribute<XmlSerializerFormatAttribute>();
                    if (attr != null)
                    {
                        return attr;
                    }
                }
            }
            return description.DeclaringContract?.ContractType?.GetCustomAttribute<XmlSerializerFormatAttribute>();
        }

        private static DataContractFormatAttribute FindDataContractFormat(OperationDescription description)
        {
            foreach (MethodInfo method in new[] { description.SyncMethod, description.TaskMethod, description.BeginMethod, description.EndMethod })
            {
                if (method != null)
                {
                    DataContractFormatAttribute attr = method.GetCustomAttribute<DataContractFormatAttribute>();
                    if (attr != null)
                    {
                        return attr;
                    }
                }
            }
            return description.DeclaringContract?.ContractType?.GetCustomAttribute<DataContractFormatAttribute>();
        }

        private static (bool IsRpc, bool IsEncoded, bool IsDataContract) GetFormat(OperationDescription description)
        {
            XmlSerializerFormatAttribute attr = FindSerializerFormat(description);
            if (attr == null)
            {
                foreach (IOperationBehavior behavior in description.OperationBehaviors)
                {
                    if (behavior is XmlSerializerOperationBehavior xmlBehavior)
                    {
                        attr = xmlBehavior.XmlSerializerFormatAttribute ?? new XmlSerializerFormatAttribute();
                        break;
                    }
                }
            }
            if (attr != null)
            {
                bool isRpc = attr.Style == OperationFormatStyle.Rpc;
                bool isEncoded = attr.Use == OperationFormatUse.Encoded;
                return (isRpc, isEncoded, false);
            }

            DataContractFormatAttribute dcAttr = FindDataContractFormat(description);
            if (dcAttr == null)
            {
                foreach (IOperationBehavior behavior in description.OperationBehaviors)
                {
                    if (behavior is DataContractSerializerOperationBehavior dcBehavior)
                    {
                        dcAttr = dcBehavior.DataContractFormatAttribute;
                        break;
                    }
                }
            }
            bool dcRpc = dcAttr?.Style == OperationFormatStyle.Rpc;
            return (dcRpc, false, true);
        }
    }
}
