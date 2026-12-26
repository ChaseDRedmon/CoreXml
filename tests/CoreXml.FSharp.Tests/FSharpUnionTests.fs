namespace CoreXml.FSharp.Tests

open System
open System.Collections.Generic
open System.IO
open System.IO.Pipelines
open System.Threading.Tasks
open CoreXml
open CoreXml.Serialization
open NUnit.Framework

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

    [<Test>]
    member _.``Tagged class DU round-trips nullary, single-field, and multi-field cases``() =
        let ptXml = XmlSerializer.Serialize<Shape>(Point)
        Assert.That(ptXml, Is.EqualTo("<Shape><Point /></Shape>"))
        Assert.That(XmlSerializer.Deserialize<Shape>(ptXml), Is.EqualTo(Point))

        let circle = Circle 2.5
        let circleXml = XmlSerializer.Serialize<Shape>(circle)
        Assert.That(circleXml, Is.EqualTo("<Shape><Circle><radius>2.5</radius></Circle></Shape>"))
        Assert.That(XmlSerializer.Deserialize<Shape>(circleXml), Is.EqualTo(circle))

        let rect = Rectangle(3.5, 4.25)
        let rectXml = XmlSerializer.Serialize<Shape>(rect)
        Assert.That(rectXml, Is.EqualTo("<Shape><Rectangle><height>3.5</height><length>4.25</length></Rectangle></Shape>"))
        Assert.That(XmlSerializer.Deserialize<Shape>(rectXml), Is.EqualTo(rect))

    [<Test>]
    member _.``DiscriminatorAttribute class DU round-trips and rejects unknown discriminator``() =
        let disk = Disk 7.5
        let xml = XmlSerializer.Serialize<DiscShape>(disk)
        Assert.That(xml, Is.EqualTo("<DiscShape kind=\"Disk\"><radius>7.5</radius></DiscShape>"))
        Assert.That(XmlSerializer.Deserialize<DiscShape>(xml), Is.EqualTo(disk))

        let box = Box(2.0, 5.0)
        let boxXml = XmlSerializer.Serialize<DiscShape>(box)
        Assert.That(boxXml, Is.EqualTo("<DiscShape kind=\"Box\"><width>2</width><height>5</height></DiscShape>"))
        Assert.That(XmlSerializer.Deserialize<DiscShape>(boxXml), Is.EqualTo(box))

        let dotXml = XmlSerializer.Serialize<DiscShape>(Dot)
        Assert.That(dotXml, Is.EqualTo("<DiscShape kind=\"Dot\" />"))
        Assert.That(XmlSerializer.Deserialize<DiscShape>(dotXml), Is.EqualTo(Dot))

        Assert.Throws<XmlProcessingException>(Action(fun () ->
            XmlSerializer.Deserialize<DiscShape>("<DiscShape kind=\"Triangle\" />") |> ignore)) |> ignore

    [<Test>]
    member _.``Struct DU round-trips all cases and enforces xsi:nil semantics``() =
        let emptyXml = XmlSerializer.Serialize<StructValue>(Empty)
        Assert.That(emptyXml, Is.EqualTo("<StructValue><Empty /></StructValue>"))
        Assert.That(XmlSerializer.Deserialize<StructValue>(emptyXml), Is.EqualTo(Empty))

        let intVal = IntVal 42
        let intXml = XmlSerializer.Serialize<StructValue>(intVal)
        Assert.That(intXml, Is.EqualTo("<StructValue><IntVal><value>42</value></IntVal></StructValue>"))
        Assert.That(XmlSerializer.Deserialize<StructValue>(intXml), Is.EqualTo(intVal))

        let pair = PairVal("hi", 9)
        let pairXml = XmlSerializer.Serialize<StructValue>(pair)
        Assert.That(pairXml, Is.EqualTo("<StructValue><PairVal><a>hi</a><b>9</b></PairVal></StructValue>"))
        Assert.That(XmlSerializer.Deserialize<StructValue>(pairXml), Is.EqualTo(pair))

        // Non-nullable F# struct DU has no null/no-case state -> xsi:nil throws
        Assert.Throws<XmlProcessingException>(Action(fun () ->
            XmlSerializer.Deserialize<StructValue>("<StructValue xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />") |> ignore)) |> ignore

        // Nullable<StructValue> accepts xsi:nil -> null
        let nullableNil = XmlSerializer.Deserialize<Nullable<StructValue>>("<StructValue xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />")
        Assert.That(nullableNil.HasValue, Is.False)

        // Reference-type class DU accepts xsi:nil -> null
        let nilShape = XmlSerializer.Deserialize<Shape>("<Shape xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />")
        Assert.That(obj.ReferenceEquals(nilShape, null), Is.True)

    [<Test>]
    member _.``Single-case, unnamed tuple, generic, namespaced, and recursive DUs round-trip``() =
        // Single-case DU
        let cid = CustomerId 1001
        let cidXml = XmlSerializer.Serialize<CustomerId>(cid)
        Assert.That(cidXml, Is.EqualTo("<CustomerId><CustomerId><Item>1001</Item></CustomerId></CustomerId>"))
        Assert.That(XmlSerializer.Deserialize<CustomerId>(cidXml), Is.EqualTo(cid))

        // Unnamed tuple fields (Item1, Item2)
        let pair = Pair(7, "seven")
        let pairXml = XmlSerializer.Serialize<UnnamedTupleUnion>(pair)
        Assert.That(pairXml, Is.EqualTo("<UnnamedTupleUnion><Pair><Item1>7</Item1><Item2>seven</Item2></Pair></UnnamedTupleUnion>"))
        Assert.That(XmlSerializer.Deserialize<UnnamedTupleUnion>(pairXml), Is.EqualTo(pair))

        // Generic DU
        let okVal: MyResult<int, string> = Ok 99
        let okXml = XmlSerializer.Serialize<MyResult<int, string>>(okVal)
        Assert.That(XmlSerializer.Deserialize<MyResult<int, string>>(okXml), Is.EqualTo(okVal))

        let errVal: MyResult<int, string> = Err "bad"
        let errXml = XmlSerializer.Serialize<MyResult<int, string>>(errVal)
        Assert.That(XmlSerializer.Deserialize<MyResult<int, string>>(errXml), Is.EqualTo(errVal))

        // Namespaced root
        let ring = Ring 3.0
        let ringXml = XmlSerializer.Serialize<NamespacedShape>(ring)
        Assert.That(ringXml, Does.Contain("urn:stx:fsharp"))
        Assert.That(XmlSerializer.Deserialize<NamespacedShape>(ringXml), Is.EqualTo(ring))

        // Recursive DU
        let expr = Add(Lit 1, Add(Lit 2, Lit 3))
        let exprXml = XmlSerializer.Serialize<Expr>(expr)
        Assert.That(XmlSerializer.Deserialize<Expr>(exprXml), Is.EqualTo(expr))

    [<Test>]
    member _.``DU inside container class and async Stream and Pipe round-trip``() = task {
        let env =
            { Title = "Sketch"
              Primary = Circle 4.0
              Items = List<Shape>([ Point; Rectangle(1.0, 2.0) ]) }

        // Sync container
        let xml = XmlSerializer.Serialize(env)
        let back = XmlSerializer.Deserialize<DrawingEnvelope>(xml)
        Assert.That(back.Title, Is.EqualTo("Sketch"))
        Assert.That(back.Primary, Is.EqualTo(Circle 4.0))
        Assert.That(back.Items.Count, Is.EqualTo(2))
        Assert.That(back.Items.[0], Is.EqualTo(Point))
        Assert.That(back.Items.[1], Is.EqualTo(Rectangle(1.0, 2.0)))

        // Async Stream
        use ms = new MemoryStream()
        do! XmlSerializer.SerializeAsync(ms, env)
        ms.Position <- 0L
        let! fromStream = XmlSerializer.DeserializeAsync<DrawingEnvelope>(ms)
        Assert.That(fromStream.Primary, Is.EqualTo(env.Primary))
        Assert.That(fromStream.Items.[1], Is.EqualTo(env.Items.[1]))

        // Async PipeWriter / PipeReader
        let pipe = Pipe()
        do! XmlSerializer.SerializeAsync(pipe.Writer, env)
        do! pipe.Writer.CompleteAsync()
        let! fromPipe = XmlSerializer.DeserializeAsync<DrawingEnvelope>(pipe.Reader)
        do! pipe.Reader.CompleteAsync()
        Assert.That(fromPipe.Primary, Is.EqualTo(env.Primary))
        Assert.That(fromPipe.Items.[0], Is.EqualTo(env.Items.[0]))
    }

    [<Test>]
    member _.``Unsupported Unwrapped F# DU and unknown tagged case reject cleanly``() =
        Assert.Throws<NotSupportedException>(Action(fun () ->
            XmlSerializer.Serialize<UnsupportedUnwrappedDu>(A 1) |> ignore)) |> ignore

        Assert.Throws<XmlProcessingException>(Action(fun () ->
            XmlSerializer.Deserialize<Shape>("<Shape><Hexagon /></Shape>") |> ignore)) |> ignore

        Assert.Throws<XmlProcessingException>(Action(fun () ->
            XmlSerializer.Deserialize<Shape>("<Shape><Circle xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /></Shape>") |> ignore)) |> ignore

    [<Test>]
    member _.``Multi-field F# DU rejects duplicate field elements on sync and async paths``() = task {
        let dupTagged = "<Shape><Rectangle><height>1.0</height><height>2.0</height><length>3.0</length></Rectangle></Shape>"
        Assert.Throws<XmlProcessingException>(Action(fun () ->
            XmlSerializer.Deserialize<Shape>(dupTagged) |> ignore)) |> ignore

        let dupDisc = "<DiscShape kind=\"Box\"><width>1.0</width><height>2.0</height><width>9.0</width></DiscShape>"
        Assert.Throws<XmlProcessingException>(Action(fun () ->
            XmlSerializer.Deserialize<DiscShape>(dupDisc) |> ignore)) |> ignore

        let dupStruct = "<StructValue><PairVal><a>first</a><b>1</b><a>second</a></PairVal></StructValue>"
        Assert.Throws<XmlProcessingException>(Action(fun () ->
            XmlSerializer.Deserialize<StructValue>(dupStruct) |> ignore)) |> ignore

        use ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(dupTagged))
        let! _ = Assert.ThrowsAsync<XmlProcessingException>(Func<Task>(fun () -> XmlSerializer.DeserializeAsync<Shape>(ms).AsTask() :> Task))
        ()
    }

    [<Test>]
    member _.``F# DU reference preservation allows valid cases and generic DUs``() =
        let opts = XmlSerializerOptions(ReferenceHandler = XmlReferenceHandler.Preserve)
        let shared = Circle 5.0
        let env =
            { Title = "Shared"
              Primary = shared
              Items = List<Shape>([ shared; Point ]) }
        let xml = XmlSerializer.Serialize(env, opts)
        let back = XmlSerializer.Deserialize<DrawingEnvelope>(xml, opts)
        Assert.That(back.Items.[0], Is.SameAs(back.Primary))
        Assert.That(back.Primary, Is.EqualTo(Circle 5.0))

        let genericShared: MyResult<int, string> = Ok 42
        let genericList = List<MyResult<int, string>>([ genericShared; genericShared ])
        let gXml = XmlSerializer.Serialize(genericList, opts)
        let gBack = XmlSerializer.Deserialize<List<MyResult<int, string>>>(gXml, opts)
        Assert.That(gBack.[1], Is.SameAs(gBack.[0]))
        Assert.That(gBack.[0], Is.EqualTo(genericShared))

    static member private AssertFastWriteAndRead<'T>(value: 'T, opts: XmlSerializerOptions, checkCore: bool, checkStream: bool, ?assertEq: 'T -> unit) = task {
        let verify actual =
            match assertEq with
            | Some f -> f actual
            | None -> Assert.That(actual, Is.EqualTo(value))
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
            Assert.That(engaged, Is.True, sprintf "Expected ReflectionFastWrite.TrySerializeToBytes to engage for %s" typeof<'T>.Name)
            let fastBytes = unbox<byte[]> writeArgs.[4]
            Assert.That(System.Text.Encoding.UTF8.GetString(fastBytes), Is.EqualTo(oracleXml))

            let readArgs: obj[] = [| oracleXml; opts; null; null |]
            let readEngaged = unbox<bool> (tryReadStrMi.Invoke(null, readArgs))
            Assert.That(readEngaged, Is.True, sprintf "Expected ReflectionFastRead.TryDeserializeString to engage for %s" typeof<'T>.Name)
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
            Assert.That(cwEngaged, Is.True, sprintf "Expected TrySerializeToCoreWriter to engage for %s" typeof<'T>.Name)
            writer.Flush()
            Assert.That(System.Text.Encoding.UTF8.GetString(cwMs.ToArray()), Is.EqualTo(oracleXml))

            if opts.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip then
                use crMs = new MemoryStream(oracleBytes)
                use reader = unbox<CoreXmlReader> (createReaderMi.Invoke(opts, [| crMs |]))
                let crArgs: obj[] = [| reader; typeof<'T>; opts; null; null |]
                let crEngaged = unbox<bool> (tryReadCoreMi.Invoke(null, crArgs))
                Assert.That(crEngaged, Is.True, sprintf "Expected TryDeserializeFromCoreReader to engage for %s" typeof<'T>.Name)
                verify (unbox<'T> crArgs.[4])

        if checkStream && not (isNull (box value)) then
            let spArgs: obj[] = [| box value; typeof<'T>; opts; null; null |]
            let spEngaged = unbox<bool> (tryStreamingMi.Invoke(null, spArgs))
            Assert.That(spEngaged, Is.True, sprintf "Expected TryGetStreamingPlan to engage for %s" typeof<'T>.Name)
            let pipe = Pipe()
            do! XmlSerializer.SerializeAsync(pipe.Writer, value, opts)
            do! pipe.Writer.CompleteAsync()
            let! fromPipe = XmlSerializer.DeserializeAsync<'T>(pipe.Reader, opts)
            do! pipe.Reader.CompleteAsync()
            verify fromPipe
    }

    [<Test>]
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
        Assert.That(XmlSerializer.Deserialize<DiscShape>("<DiscShape kind=\"Box\"><WIDTH>2</WIDTH><HEIGHT>5</HEIGHT></DiscShape>", ciOpts), Is.EqualTo(Box(2.0, 5.0)))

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
        Assert.Throws<XmlProcessingException>(Action(fun () -> XmlSerializer.Serialize<Expr>(ast, shallowOpts) |> ignore)) |> ignore
        let astXml = XmlSerializer.Serialize<Expr>(ast, defaultOpts)
        Assert.Throws<XmlProcessingException>(Action(fun () -> XmlSerializer.Deserialize<Expr>(astXml, shallowOpts) |> ignore)) |> ignore

        // Nested in F# record + root array / List / Dictionary of F# DUs
        let env =
            { Title = "FastSketch"
              Primary = Circle 4.0
              Items = List<Shape>([ Point; Rectangle(1.0, 2.0) ]) }
        do! FSharpUnionTests.AssertFastWriteAndRead<DrawingEnvelope>(env, defaultOpts, true, true, fun actual ->
            Assert.That(actual.Title, Is.EqualTo("FastSketch"))
            Assert.That(actual.Primary, Is.EqualTo(Circle 4.0))
            Assert.That(actual.Items, Is.EqualTo(env.Items :> obj)))

        let arr = [| Point; Circle 1.5; Rectangle(2.0, 3.0) |]
        do! FSharpUnionTests.AssertFastWriteAndRead<Shape[]>(arr, defaultOpts, false, false, fun actual ->
            Assert.That(actual, Is.EqualTo(arr :> obj)))

        let listShapes = List<Shape>([ Point; Circle 3.0; Rectangle(4.0, 5.0) ])
        do! FSharpUnionTests.AssertFastWriteAndRead<List<Shape>>(listShapes, defaultOpts, false, false, fun actual ->
            Assert.That(actual, Is.EqualTo(listShapes :> obj)))

        let dict = Dictionary<string, Shape>()
        dict.["p"] <- Point
        dict.["c"] <- Circle 9.0
        do! FSharpUnionTests.AssertFastWriteAndRead<Dictionary<string, Shape>>(dict, defaultOpts, false, false, fun actual ->
            Assert.That(actual.Count, Is.EqualTo(2))
            Assert.That(actual.["p"], Is.EqualTo(Point))
            Assert.That(actual.["c"], Is.EqualTo(Circle 9.0)))
    }

    [<Test>]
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
        Assert.That(unbox<bool> (tryReadShapeStr.Invoke(null, shapeStrArgs)), Is.True)
        Assert.That(unbox<Shape> shapeStrArgs.[3], Is.EqualTo(Circle 2.5))

        use shapeMs = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(taggedCiXml))
        use shapeReader = unbox<CoreXmlReader> (createReaderMi.Invoke(ciOpts, [| shapeMs |]))
        let shapeCrArgs: obj[] = [| shapeReader; typeof<Shape>; ciOpts; null; null |]
        Assert.That(unbox<bool> (tryReadCoreMi.Invoke(null, shapeCrArgs)), Is.True)
        Assert.That(unbox<Shape> shapeCrArgs.[4], Is.EqualTo(Circle 2.5))

        let discCiXml = "<DiscShape kind=\"bOx\"><WIDTH>2</WIDTH><HEIGHT>5</HEIGHT></DiscShape>"
        let tryReadDiscStr = tryReadStringGenMi.MakeGenericMethod([| typeof<DiscShape> |])
        let discStrArgs: obj[] = [| discCiXml; ciOpts; null; null |]
        Assert.That(unbox<bool> (tryReadDiscStr.Invoke(null, discStrArgs)), Is.True)
        Assert.That(unbox<DiscShape> discStrArgs.[3], Is.EqualTo(Box(2.0, 5.0)))

        use discMs = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(discCiXml))
        use discReader = unbox<CoreXmlReader> (createReaderMi.Invoke(ciOpts, [| discMs |]))
        let discCrArgs: obj[] = [| discReader; typeof<DiscShape>; ciOpts; null; null |]
        Assert.That(unbox<bool> (tryReadCoreMi.Invoke(null, discCrArgs)), Is.True)
        Assert.That(unbox<DiscShape> discCrArgs.[4], Is.EqualTo(Box(2.0, 5.0)))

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
        Assert.That(unbox<bool> (tryWriteBytesMi.Invoke(null, writeArgs)), Is.False)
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
        Assert.That(oracleEx, Is.Not.Null)
        Assert.That(actualEx, Is.Not.Null)
        Assert.That(actualEx.GetType(), Is.EqualTo(oracleEx.GetType()))
