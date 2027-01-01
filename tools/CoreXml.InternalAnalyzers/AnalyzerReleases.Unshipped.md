### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
CXMS001 | CoreXml.Security | Error | ArrayPool.Return must explicitly clear returned arrays
CXMS002 | CoreXml.Security | Error | Do not use stackalloc in CoreXml production libraries
CXMS003 | CoreXml.Security | Error | zeroBuffersOnDispose must not be constant false
CXMS004 | CoreXml.Security | Error | Regex usage must specify an explicit match timeout
CXMS005 | CoreXml.Security | Error | Locally created CoreXml pooled IDisposable instances must be disposed
CXMS006 | CoreXml.Security | Error | Clear or swap mutable array fields before returning them to an ArrayPool
CXMS007 | CoreXml.Security | Error | Catch InvalidDataException alongside IOException around ZIP or deflate operations
CXMS008 | CoreXml.Security | Error | Isolate disposal of multiple owned resources with try/finally
CXMS009 | CoreXml.Security | Error | Guard sequential pooled rentals with try/finally or using
CXMS010 | CoreXml.Security | Error | Do not interpolate raw caught exception messages into thrown exceptions
