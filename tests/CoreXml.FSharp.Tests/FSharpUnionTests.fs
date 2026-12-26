namespace CoreXml.FSharp.Tests

open System
open System.Collections.Generic
open System.IO
open System.IO.Pipelines
open CoreXml
open CoreXml.Serialization
open Xunit

type Shape =
    | Point
    | Circle of radius: float
    | Rectangle of height: float * length: float

[<XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "kind", DiscriminatorNamespace = "")>]
type DiscShape =
    | Dot
    | Disk of radius: float
    | Box of width: float * height: float

[<Struct>]
type StructValue =
    | Empty
    | IntVal of value: int
    | PairVal of a: string * b: int

type CustomerId = CustomerId of int

type UnnamedTupleUnion =
    | Pair of int * string
    | Single of bool

type MyResult<'T, 'E> =
    | Ok of value: 'T
    | Err of message: 'E

type Expr =
    | Lit of value: int
    | Add of left: Expr * right: Expr

[<XmlRoot("CustomShape", Namespace = "urn:stx:fsharp")>]
type NamespacedShape =
    | Origin
    | Ring of radius: float

[<XmlUnion(Representation = XmlUnionRepresentation.Unwrapped)>]
type UnsupportedUnwrappedDu =
    | A of x: int
    | B of y: string

[<XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "kind", DiscriminatorNamespace = "")>]
type CollidingAttrDiscDu =
    | Clash of kind: string * label: string

[<CLIMutable>]
type DrawingEnvelope =
    { Title: string
      Primary: Shape
      Items: List<Shape> }

type private OracleWriteStream() =
    inherit MemoryStream()

type FSharpUnionTests() =

    [<Fact>]
    member _.``Tagged class DU round-trips nullary, single-field, and multi-field cases``() =
        let ptXml = XmlSerializer.Serialize<Shape>(Point)
        Assert.Equal("<Shape><Point /></Shape>", ptXml)
        Assert.Equal(Point, XmlSerializer.Deserialize<Shape>(ptXml))

        let circle = Circle 2.5
        let circleXml = XmlSerializer.Serialize<Shape>(circle)
        Assert.Equal("<Shape><Circle><radius>2.5</radius></Circle></Shape>", circleXml)
        Assert.Equal(circle, XmlSerializer.Deserialize<Shape>(circleXml))

        let rect = Rectangle(3.5, 4.25)
        let rectXml = XmlSerializer.Serialize<Shape>(rect)
        Assert.Equal("<Shape><Rectangle><height>3.5</height><length>4.25</length></Rectangle></Shape>", rectXml)
        Assert.Equal(rect, XmlSerializer.Deserialize<Shape>(rectXml))

    [<Fact>]
    member _.``DiscriminatorAttribute class DU round-trips and rejects unknown discriminator``() =
        let disk = Disk 7.5
        let xml = XmlSerializer.Serialize<DiscShape>(disk)
        Assert.Equal("<DiscShape kind=\"Disk\"><radius>7.5</radius></DiscShape>", xml)
        Assert.Equal(disk, XmlSerializer.Deserialize<DiscShape>(xml))

        let box = Box(2.0, 5.0)
        let boxXml = XmlSerializer.Serialize<DiscShape>(box)
        Assert.Equal("<DiscShape kind=\"Box\"><width>2</width><height>5</height></DiscShape>", boxXml)
        Assert.Equal(box, XmlSerializer.Deserialize<DiscShape>(boxXml))

        let dotXml = XmlSerializer.Serialize<DiscShape>(Dot)
        Assert.Equal("<DiscShape kind=\"Dot\" />", dotXml)
        Assert.Equal(Dot, XmlSerializer.Deserialize<DiscShape>(dotXml))

        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<DiscShape>("<DiscShape kind=\"Triangle\" />") |> ignore) |> ignore

    [<Fact>]
    member _.``Struct DU round-trips all cases and enforces xsi:nil semantics``() =
        let emptyXml = XmlSerializer.Serialize<StructValue>(Empty)
        Assert.Equal("<StructValue><Empty /></StructValue>", emptyXml)
        Assert.Equal(Empty, XmlSerializer.Deserialize<StructValue>(emptyXml))

        let intVal = IntVal 42
        let intXml = XmlSerializer.Serialize<StructValue>(intVal)
        Assert.Equal("<StructValue><IntVal><value>42</value></IntVal></StructValue>", intXml)
        Assert.Equal(intVal, XmlSerializer.Deserialize<StructValue>(intXml))

        let pair = PairVal("hi", 9)
        let pairXml = XmlSerializer.Serialize<StructValue>(pair)
        Assert.Equal("<StructValue><PairVal><a>hi</a><b>9</b></PairVal></StructValue>", pairXml)
        Assert.Equal(pair, XmlSerializer.Deserialize<StructValue>(pairXml))

        // Non-nullable F# struct DU has no null/no-case state -> xsi:nil throws
        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<StructValue>("<StructValue xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />") |> ignore) |> ignore

        // Nullable<StructValue> accepts xsi:nil -> null
        let nullableNil = XmlSerializer.Deserialize<Nullable<StructValue>>("<StructValue xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />")
        Assert.False(nullableNil.HasValue)

        // Reference-type class DU accepts xsi:nil -> null
        let nilShape = XmlSerializer.Deserialize<Shape>("<Shape xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />")
        Assert.True(obj.ReferenceEquals(nilShape, null))

    [<Fact>]
    member _.``Single-case, unnamed tuple, generic, namespaced, and recursive DUs round-trip``() =
        // Single-case DU
        let cid = CustomerId 1001
        let cidXml = XmlSerializer.Serialize<CustomerId>(cid)
        Assert.Equal("<CustomerId><CustomerId><Item>1001</Item></CustomerId></CustomerId>", cidXml)
        Assert.Equal(cid, XmlSerializer.Deserialize<CustomerId>(cidXml))

        // Unnamed tuple fields (Item1, Item2)
        let pair = Pair(7, "seven")
        let pairXml = XmlSerializer.Serialize<UnnamedTupleUnion>(pair)
        Assert.Equal("<UnnamedTupleUnion><Pair><Item1>7</Item1><Item2>seven</Item2></Pair></UnnamedTupleUnion>", pairXml)
        Assert.Equal(pair, XmlSerializer.Deserialize<UnnamedTupleUnion>(pairXml))

        // Generic DU
        let okVal: MyResult<int, string> = Ok 99
        let okXml = XmlSerializer.Serialize<MyResult<int, string>>(okVal)
        Assert.Equal(okVal, XmlSerializer.Deserialize<MyResult<int, string>>(okXml))

        let errVal: MyResult<int, string> = Err "bad"
        let errXml = XmlSerializer.Serialize<MyResult<int, string>>(errVal)
        Assert.Equal(errVal, XmlSerializer.Deserialize<MyResult<int, string>>(errXml))

        // Namespaced root
        let ring = Ring 3.0
        let ringXml = XmlSerializer.Serialize<NamespacedShape>(ring)
        Assert.Contains("urn:stx:fsharp", ringXml, StringComparison.Ordinal)
        Assert.Equal(ring, XmlSerializer.Deserialize<NamespacedShape>(ringXml))

        // Recursive DU
        let expr = Add(Lit 1, Add(Lit 2, Lit 3))
        let exprXml = XmlSerializer.Serialize<Expr>(expr)
        Assert.Equal(expr, XmlSerializer.Deserialize<Expr>(exprXml))

    [<Fact>]
    member _.``DU inside container class and async Stream and Pipe round-trip``() = task {
        let env =
            { Title = "Sketch"
              Primary = Circle 4.0
              Items = List<Shape>([ Point; Rectangle(1.0, 2.0) ]) }

        // Sync container
        let xml = XmlSerializer.Serialize(env)
        let back = XmlSerializer.Deserialize<DrawingEnvelope>(xml)
        Assert.Equal("Sketch", back.Title)
        Assert.Equal(Circle 4.0, back.Primary)
        Assert.Equal(2, back.Items.Count)
        Assert.Equal(Point, back.Items.[0])
        Assert.Equal(Rectangle(1.0, 2.0), back.Items.[1])

        // Async Stream
        use ms = new MemoryStream()
        do! XmlSerializer.SerializeAsync(ms, env)
        ms.Position <- 0L
        let! fromStream = XmlSerializer.DeserializeAsync<DrawingEnvelope>(ms)
        Assert.Equal(env.Primary, fromStream.Primary)
        Assert.Equal(env.Items.[1], fromStream.Items.[1])

        // Async PipeWriter / PipeReader
        let pipe = Pipe()
        do! XmlSerializer.SerializeAsync(pipe.Writer, env)
        do! pipe.Writer.CompleteAsync()
        let! fromPipe = XmlSerializer.DeserializeAsync<DrawingEnvelope>(pipe.Reader)
        do! pipe.Reader.CompleteAsync()
        Assert.Equal(env.Primary, fromPipe.Primary)
        Assert.Equal(env.Items.[0], fromPipe.Items.[0])
    }

    [<Fact>]
    member _.``Unsupported Unwrapped F# DU and unknown tagged case reject cleanly``() =
        Assert.Throws<NotSupportedException>(fun () ->
            XmlSerializer.Serialize<UnsupportedUnwrappedDu>(A 1) |> ignore) |> ignore

        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<Shape>("<Shape><Hexagon /></Shape>") |> ignore) |> ignore

        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<Shape>("<Shape><Circle xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /></Shape>") |> ignore) |> ignore

    [<Fact>]
    member _.``Multi-field F# DU rejects duplicate field elements on sync and async paths``() = task {
        let dupTagged = "<Shape><Rectangle><height>1.0</height><height>2.0</height><length>3.0</length></Rectangle></Shape>"
        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<Shape>(dupTagged) |> ignore) |> ignore

        let dupDisc = "<DiscShape kind=\"Box\"><width>1.0</width><height>2.0</height><width>9.0</width></DiscShape>"
        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<DiscShape>(dupDisc) |> ignore) |> ignore

        let dupStruct = "<StructValue><PairVal><a>first</a><b>1</b><a>second</a></PairVal></StructValue>"
        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<StructValue>(dupStruct) |> ignore) |> ignore

        use ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(dupTagged))
        let! _ = Assert.ThrowsAsync<XmlProcessingException>(fun () -> XmlSerializer.DeserializeAsync<Shape>(ms).AsTask())
        ()
    }

    [<Fact>]
    member _.``F# DU reference preservation allows valid cases and generic DUs``() =
        let opts = XmlSerializerOptions(ReferenceHandler = XmlReferenceHandler.Preserve)
        let shared = Circle 5.0
        let env =
            { Title = "Shared"
              Primary = shared
              Items = List<Shape>([ shared; Point ]) }
        let xml = XmlSerializer.Serialize(env, opts)
        let back = XmlSerializer.Deserialize<DrawingEnvelope>(xml, opts)
        Assert.Same(back.Primary, back.Items.[0])
        Assert.Equal(Circle 5.0, back.Primary)

        let genericShared: MyResult<int, string> = Ok 42
        let genericList = List<MyResult<int, string>>([ genericShared; genericShared ])
        let gXml = XmlSerializer.Serialize(genericList, opts)
        let gBack = XmlSerializer.Deserialize<List<MyResult<int, string>>>(gXml, opts)
        Assert.Same(gBack.[0], gBack.[1])
        Assert.Equal(Ok 42, gBack.[0])

    static member private AssertFastWriteAndRead<'T>(value: 'T, opts: XmlSerializerOptions, checkCore: bool, checkStream: bool, ?assertEq: 'T -> unit) = task {
        let verify actual =
            match assertEq with
            | Some f -> f actual
            | None -> Assert.Equal<'T>(value, actual)
        let asm = typeof<XmlSerializer>.Assembly
        let fastWriteType = asm.GetType("CoreXml.Internal.ReflectionFastWrite", throwOnError = true)
        let fastReadType = asm.GetType("CoreXml.Internal.ReflectionFastRead", throwOnError = true)
        let flags = System.Reflection.BindingFlags.NonPublic ||| System.Reflection.BindingFlags.Static

        let tryWriteBytesMi =
            fastWriteType.GetMethods(flags)
            |> Array.find (fun m -> m.Name = "TrySerializeToBytes" && not m.IsGenericMethodDefinition && m.GetParameters().Length = 5)
        let tryWriteCoreMi =
            fastWriteType.GetMethods(flags)
            |> Array.find (fun m -> m.Name = "TrySerializeToCoreWriter" && not m.IsGenericMethodDefinition && m.GetParameters().Length = 5)
        let tryStreamingMi =
            fastWriteType.GetMethods(flags)
            |> Array.find (fun m -> m.Name = "TryGetStreamingPlan" && not m.IsGenericMethodDefinition && m.GetParameters().Length = 5)
        let tryReadCoreMi =
            fastReadType.GetMethods(flags)
            |> Array.find (fun m -> m.Name = "TryDeserializeFromCoreReader" && not m.IsGenericMethodDefinition && m.GetParameters().Length = 5)
        let tryReadStringGenMi =
            fastReadType.GetMethods(flags)
            |> Array.find (fun m -> m.Name = "TryDeserializeString" && m.IsGenericMethodDefinition && m.GetParameters().Length = 4)

        if not opts.IsReadOnly then opts.MakeReadOnly()
        use oracleMs = new OracleWriteStream()
        XmlSerializer.Serialize(oracleMs, box value, typeof<'T>, opts)
        let oracleBytes = oracleMs.ToArray()
        let oracleXml = System.Text.Encoding.UTF8.GetString(oracleBytes)
        let tryReadStrMi = tryReadStringGenMi.MakeGenericMethod([| typeof<'T> |])

        // Cold + warmed fast write & read
        for _ in 0..3 do
            let writeArgs: obj[] = [| box value; typeof<'T>; opts; null; null |]
            let engaged = unbox<bool> (tryWriteBytesMi.Invoke(null, writeArgs))
            Assert.True(engaged, sprintf "Expected ReflectionFastWrite.TrySerializeToBytes to engage for %s" typeof<'T>.Name)
            let fastBytes = unbox<byte[]> writeArgs.[4]
            Assert.Equal(oracleXml, System.Text.Encoding.UTF8.GetString(fastBytes))

            let readArgs: obj[] = [| oracleXml; opts; null; null |]
            let readEngaged = unbox<bool> (tryReadStrMi.Invoke(null, readArgs))
            Assert.True(readEngaged, sprintf "Expected ReflectionFastRead.TryDeserializeString to engage for %s" typeof<'T>.Name)
            verify (unbox<'T> readArgs.[3])

            // Public UTF-8 span deserialization
            let fromBytes = XmlSerializer.Deserialize<'T>(ReadOnlySpan<byte>(oracleBytes), opts)
            verify fromBytes

        if checkCore && not opts.WriteIndented && not (isNull (box value)) then
            let instFlags = System.Reflection.BindingFlags.NonPublic ||| System.Reflection.BindingFlags.Instance
            let createWriterMi = typeof<XmlSerializerOptions>.GetMethod("CreateCandidateWriter", instFlags, null, [| typeof<Stream> |], null)
            let createReaderMi = typeof<XmlSerializerOptions>.GetMethod("CreateSerializerReader", instFlags, null, [| typeof<Stream> |], null)
            use cwMs = new MemoryStream()
            use writer = unbox<CoreXmlWriter> (createWriterMi.Invoke(opts, [| cwMs |]))
            let cwArgs: obj[] = [| writer; box value; typeof<'T>; opts; null |]
            let cwEngaged = unbox<bool> (tryWriteCoreMi.Invoke(null, cwArgs))
            Assert.True(cwEngaged, sprintf "Expected TrySerializeToCoreWriter to engage for %s" typeof<'T>.Name)
            writer.Flush()
            Assert.Equal(oracleXml, System.Text.Encoding.UTF8.GetString(cwMs.ToArray()))

            if opts.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip then
                use crMs = new MemoryStream(oracleBytes)
                use reader = unbox<CoreXmlReader> (createReaderMi.Invoke(opts, [| crMs |]))
                let crArgs: obj[] = [| reader; typeof<'T>; opts; null; null |]
                let crEngaged = unbox<bool> (tryReadCoreMi.Invoke(null, crArgs))
                Assert.True(crEngaged, sprintf "Expected TryDeserializeFromCoreReader to engage for %s" typeof<'T>.Name)
                verify (unbox<'T> crArgs.[4])

        if checkStream && not (isNull (box value)) then
            let spArgs: obj[] = [| box value; typeof<'T>; opts; null; null |]
            let spEngaged = unbox<bool> (tryStreamingMi.Invoke(null, spArgs))
            Assert.True(spEngaged, sprintf "Expected TryGetStreamingPlan to engage for %s" typeof<'T>.Name)
            let pipe = Pipe()
            do! XmlSerializer.SerializeAsync(pipe.Writer, value, opts)
            do! pipe.Writer.CompleteAsync()
            let! fromPipe = XmlSerializer.DeserializeAsync<'T>(pipe.Reader, opts)
            do! pipe.Reader.CompleteAsync()
            verify fromPipe
    }

    [<Fact>]
    member _.``F# DUs engage runtime fast-path write and read with byte-for-byte oracle parity``() = task {
        let defaultOpts = XmlSerializerOptions()
        let indentedOpts = XmlSerializerOptions(WriteIndented = true)
        let disallowOpts = XmlSerializerOptions(UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow)
        let ciOpts = XmlSerializerOptions(PropertyNameCaseInsensitive = true)

        // Nullary, single-field, multi-field, unnamed tuple, single-case, generic, namespaced
        do! FSharpUnionTests.AssertFastWriteAndRead<Shape>(Point, defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<Shape>(Circle 2.5, defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<Shape>(Rectangle(3.5, 4.25), defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<Shape>(Rectangle(1.0, 2.0), indentedOpts, false, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<CustomerId>(CustomerId 42, defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<UnnamedTupleUnion>(Pair(7, "seven"), defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<MyResult<int, string>>(Ok 99, defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<MyResult<int, string>>(Err "boom", defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<NamespacedShape>(Ring 6.25, defaultOpts, true, true)

        // DiscriminatorAttribute DU under default, Disallow, and PropertyNameCaseInsensitive
        do! FSharpUnionTests.AssertFastWriteAndRead<DiscShape>(Dot, disallowOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<DiscShape>(Disk 7.5, disallowOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<DiscShape>(Box(2.0, 5.0), disallowOpts, true, true)
        Assert.Equal(Box(2.0, 5.0), XmlSerializer.Deserialize<DiscShape>("<DiscShape kind=\"Box\"><WIDTH>2</WIDTH><HEIGHT>5</HEIGHT></DiscShape>", ciOpts))

        // [<Struct>] DU & Nullable<StructValue>
        do! FSharpUnionTests.AssertFastWriteAndRead<StructValue>(Empty, defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<StructValue>(IntVal 17, defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<StructValue>(PairVal("alpha", 9), defaultOpts, true, true)
        do! FSharpUnionTests.AssertFastWriteAndRead<Nullable<StructValue>>(Nullable(IntVal 5), defaultOpts, true, false)
        do! FSharpUnionTests.AssertFastWriteAndRead<Nullable<StructValue>>(Nullable(), defaultOpts, false, false)

        // Recursive F# DU AST + MaxDepth enforcement
        let ast = Add(Lit 1, Add(Lit 2, Add(Lit 3, Lit 4)))
        do! FSharpUnionTests.AssertFastWriteAndRead<Expr>(ast, defaultOpts, true, true)
        let shallowOpts = XmlSerializerOptions(MaxDepth = 5)
        Assert.Throws<XmlProcessingException>(fun () -> XmlSerializer.Serialize<Expr>(ast, shallowOpts) |> ignore) |> ignore
        let astXml = XmlSerializer.Serialize<Expr>(ast, defaultOpts)
        Assert.Throws<XmlProcessingException>(fun () -> XmlSerializer.Deserialize<Expr>(astXml, shallowOpts) |> ignore) |> ignore

        // Nested in F# record + root array / List / Dictionary of F# DUs
        let env =
            { Title = "FastSketch"
              Primary = Circle 4.0
              Items = List<Shape>([ Point; Rectangle(1.0, 2.0) ]) }
        do! FSharpUnionTests.AssertFastWriteAndRead<DrawingEnvelope>(env, defaultOpts, true, true, fun actual ->
            Assert.Equal("FastSketch", actual.Title)
            Assert.Equal(Circle 4.0, actual.Primary)
            Assert.Equal<Shape>(env.Items, actual.Items))

        let arr = [| Point; Circle 1.5; Rectangle(2.0, 3.0) |]
        do! FSharpUnionTests.AssertFastWriteAndRead<Shape[]>(arr, defaultOpts, false, false, fun actual ->
            Assert.Equal<Shape>(arr, actual))

        let listShapes = List<Shape>([ Point; Circle 3.0; Rectangle(4.0, 5.0) ])
        do! FSharpUnionTests.AssertFastWriteAndRead<List<Shape>>(listShapes, defaultOpts, false, false, fun actual ->
            Assert.Equal<Shape>(listShapes, actual))

        let dict = Dictionary<string, Shape>()
        dict.["p"] <- Point
        dict.["c"] <- Circle 9.0
        do! FSharpUnionTests.AssertFastWriteAndRead<Dictionary<string, Shape>>(dict, defaultOpts, false, false, fun actual ->
            Assert.Equal(2, actual.Count)
            Assert.Equal(Point, actual.["p"])
            Assert.Equal(Circle 9.0, actual.["c"]))
    }

    [<Fact>]
    member _.``F# DU case-insensitive case names and colliding DiscriminatorAttribute attribute field match oracle``() =
        let asm = typeof<XmlSerializer>.Assembly
        let fastWriteType = asm.GetType("CoreXml.Internal.ReflectionFastWrite", throwOnError = true)
        let fastReadType = asm.GetType("CoreXml.Internal.ReflectionFastRead", throwOnError = true)
        let flags = System.Reflection.BindingFlags.NonPublic ||| System.Reflection.BindingFlags.Static
        let instFlags = System.Reflection.BindingFlags.NonPublic ||| System.Reflection.BindingFlags.Instance
        let tryWriteBytesMi =
            fastWriteType.GetMethods(flags)
            |> Array.find (fun m -> m.Name = "TrySerializeToBytes" && not m.IsGenericMethodDefinition && m.GetParameters().Length = 5)
        let tryReadCoreMi =
            fastReadType.GetMethods(flags)
            |> Array.find (fun m -> m.Name = "TryDeserializeFromCoreReader" && not m.IsGenericMethodDefinition && m.GetParameters().Length = 5)
        let tryReadStringGenMi =
            fastReadType.GetMethods(flags)
            |> Array.find (fun m -> m.Name = "TryDeserializeString" && m.IsGenericMethodDefinition && m.GetParameters().Length = 4)
        let createReaderMi = typeof<XmlSerializerOptions>.GetMethod("CreateSerializerReader", instFlags, null, [| typeof<Stream> |], null)

        // Regression #6 (F#): PropertyNameCaseInsensitive matches case-variant Tagged and DiscriminatorAttribute F# DU case names on BOTH FastXmlReader AND CoreXmlReader
        let ciOpts = XmlSerializerOptions(PropertyNameCaseInsensitive = true)
        ciOpts.MakeReadOnly()

        let taggedCiXml = "<Shape><cIrClE><RADIUS>2.5</RADIUS></cIrClE></Shape>"
        let tryReadShapeStr = tryReadStringGenMi.MakeGenericMethod([| typeof<Shape> |])
        let shapeStrArgs: obj[] = [| taggedCiXml; ciOpts; null; null |]
        Assert.True(unbox<bool> (tryReadShapeStr.Invoke(null, shapeStrArgs)))
        Assert.Equal(Circle 2.5, unbox<Shape> shapeStrArgs.[3])

        use shapeMs = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(taggedCiXml))
        use shapeReader = unbox<CoreXmlReader> (createReaderMi.Invoke(ciOpts, [| shapeMs |]))
        let shapeCrArgs: obj[] = [| shapeReader; typeof<Shape>; ciOpts; null; null |]
        Assert.True(unbox<bool> (tryReadCoreMi.Invoke(null, shapeCrArgs)))
        Assert.Equal(Circle 2.5, unbox<Shape> shapeCrArgs.[4])

        let discCiXml = "<DiscShape kind=\"bOx\"><WIDTH>2</WIDTH><HEIGHT>5</HEIGHT></DiscShape>"
        let tryReadDiscStr = tryReadStringGenMi.MakeGenericMethod([| typeof<DiscShape> |])
        let discStrArgs: obj[] = [| discCiXml; ciOpts; null; null |]
        Assert.True(unbox<bool> (tryReadDiscStr.Invoke(null, discStrArgs)))
        Assert.Equal(Box(2.0, 5.0), unbox<DiscShape> discStrArgs.[3])

        use discMs = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(discCiXml))
        use discReader = unbox<CoreXmlReader> (createReaderMi.Invoke(ciOpts, [| discMs |]))
        let discCrArgs: obj[] = [| discReader; typeof<DiscShape>; ciOpts; null; null |]
        Assert.True(unbox<bool> (tryReadCoreMi.Invoke(null, discCrArgs)))
        Assert.Equal(Box(2.0, 5.0), unbox<DiscShape> discCrArgs.[4])

        // Regression #9 (F#): F# DiscriminatorAttribute DU with colliding [XmlAttribute("kind")] field declines fast write cleanly (no duplicate attribute emitted!)
        let baseInfo = CoreXml.Serialization.Metadata.ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof<CollidingAttrDiscDu>)
        let unionMetaProp = typeof<CoreXml.Serialization.Metadata.XmlTypeInfo>.GetProperty("UnionMetadata", instFlags)
        let baseMeta = unionMetaProp.GetValue(baseInfo)
        let metaType = baseMeta.GetType()
        let basePlan = metaType.GetProperty("FSharpPlan", instFlags).GetValue(baseMeta)
        let planType = basePlan.GetType()
        let readTag = planType.GetProperty("ReadTag", instFlags).GetValue(basePlan)
        let baseCases = planType.GetProperty("Cases", instFlags).GetValue(basePlan) :?> Array
        let baseCase = baseCases.GetValue(0)
        let caseType = baseCase.GetType()
        let baseFields = caseType.GetProperty("Fields", instFlags).GetValue(baseCase) :?> Array
        let fieldType = baseFields.GetValue(0).GetType()
        let f0 = baseFields.GetValue(0)
        let f1 = baseFields.GetValue(1)
        let fieldCtor = fieldType.GetConstructors(instFlags).[0]
        let attrField0 =
            fieldCtor.Invoke([|
                fieldType.GetProperty("ClrName", instFlags).GetValue(f0)
                box "kind"
                box ""
                fieldType.GetProperty("FieldType", instFlags).GetValue(f0)
                box true
            |])
        let newFields = Array.CreateInstance(fieldType, 2)
        newFields.SetValue(attrField0, 0)
        newFields.SetValue(f1, 1)
        let caseCtor = caseType.GetConstructors(instFlags).[0]
        let newCase =
            caseCtor.Invoke([|
                caseType.GetProperty("Tag", instFlags).GetValue(baseCase)
                caseType.GetProperty("ClrName", instFlags).GetValue(baseCase)
                caseType.GetProperty("XmlName", instFlags).GetValue(baseCase)
                caseType.GetProperty("NamespaceUri", instFlags).GetValue(baseCase)
                newFields
                caseType.GetProperty("ReadFields", instFlags).GetValue(baseCase)
                caseType.GetProperty("Construct", instFlags).GetValue(baseCase)
            |])
        let newCases = Array.CreateInstance(caseType, 1)
        newCases.SetValue(newCase, 0)
        let newPlan = planType.GetConstructors(instFlags).[0].Invoke([| typeof<CollidingAttrDiscDu>; readTag; newCases |])
        let metaCtor = metaType.GetConstructors(instFlags).[0]
        let newMeta =
            metaCtor.Invoke([|
                typeof<CollidingAttrDiscDu>
                box (Array.Empty<XmlUnionCaseInfo>())
                box XmlUnionRepresentation.DiscriminatorAttribute
                null
                null
                null
                null
                null
                null
                box "kind"
                box ""
                newPlan
            |])
        let createUnionCoreMi = typeof<CoreXml.Serialization.Metadata.XmlTypeInfo>.GetMethod("CreateUnionCore", flags)
        let collidingInfo =
            createUnionCoreMi.Invoke(null, [| typeof<CollidingAttrDiscDu>; box "CollidingAttrDiscDu"; box ""; newMeta |])
            :?> CoreXml.Serialization.Metadata.XmlTypeInfo
        let resolver =
            { new CoreXml.Serialization.Metadata.IXmlTypeInfoResolver with
                member _.GetTypeInfo(t) =
                    if t = typeof<CollidingAttrDiscDu> then collidingInfo
                    else CoreXml.Serialization.Metadata.ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(t) }
        let clashOpts = XmlSerializerOptions(TypeInfoResolver = resolver)
        clashOpts.MakeReadOnly()
        let clashVal = Clash("dup", "lbl")
        let writeArgs: obj[] = [| box clashVal; typeof<CollidingAttrDiscDu>; clashOpts; null; null |]
        Assert.False(unbox<bool> (tryWriteBytesMi.Invoke(null, writeArgs)))
        // Verify Serialize matches general engine oracle exception
        let oracleEx =
            try
                use oms = new OracleWriteStream()
                XmlSerializer.Serialize(oms, box clashVal, typeof<CollidingAttrDiscDu>, clashOpts)
                null
            with ex -> ex
        let actualEx =
            try
                XmlSerializer.Serialize<CollidingAttrDiscDu>(clashVal, clashOpts) |> ignore
                null
            with ex -> ex
        Assert.NotNull(oracleEx)
        Assert.NotNull(actualEx)
        Assert.Equal(oracleEx.GetType(), actualEx.GetType())
