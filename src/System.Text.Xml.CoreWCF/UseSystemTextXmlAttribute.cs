// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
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
    /// Operation-level opt-in that serializes the body and header of the XMLSerializer
    /// message format with System.Text.Xml.
    /// </summary>
    /// <remarks>
    /// Apply this attribute to an operation method to use the STX serializer for that
    /// operation. CoreWCF discovers IOperationBehavior attributes on the operation method
    /// (not on the contract), so it is applied per operation. The operation must also use
    /// the XML serializer format (<see cref="XmlSerializerFormatAttribute"/>). A single
    /// application header can declare MustUnderstand, an absolute Actor URI and Relay.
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

            ValidateOperation(description);
            XmlSerializerContext serializerContext = ResolveSerializerContext();
            var (isRpc, isEncoded) = GetFormat(description);
            dispatch.Formatter = new StxOperationFormatter(description, isRpc, isEncoded, serializerContext);
            dispatch.DeserializeRequest = true;
            dispatch.SerializeReply = !description.IsOneWay;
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
            var (isRpc, isEncoded) = GetFormat(description);
            proxy.Formatter = new StxOperationFormatter(description, isRpc, isEncoded, serializerContext);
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
            // The encoded use is exposed by the attribute's surface but not implemented by
            // the adapter (the stock formatter's WriteBodyAttributes encoding contributions
            // are not reproduced), so reject it at startup like other unsupported layouts.
            XmlSerializerFormatAttribute format = FindSerializerFormat(description);
            if (format != null && format.Use == OperationFormatUse.Encoded)
            {
                throw new NotSupportedException(
                    $"The STX CoreWCF adapter does not support the encoded message use on '{description.Name}'; " +
                    "use literal (the default) or the stock formatter.");
            }

            foreach (MessageDescription message in description.Messages)
            {
                ValidateBody(message);
                ValidateHeaders(message);
            }
        }

        // Body parts must be single (not repeated/collection).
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
        }

        // The serializer supports one statically declared value per header.
        // Addressing belongs to the binding, and no receiver assumes role/none.
        private static void ValidateHeaders(MessageDescription message)
        {
            foreach (MessageHeaderDescription header in message.Headers)
            {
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

        private static (bool IsRpc, bool IsEncoded) GetFormat(OperationDescription description)
        {
            XmlSerializerFormatAttribute attr = FindSerializerFormat(description);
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
