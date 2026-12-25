using System.Runtime.InteropServices;
using Meloberry.Application.Pdf;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Infrastructure.Pdf.Analysis;

/// <summary>
/// Zero-NuGet Windows 10/11 native local OCR adapter backed by <c>Windows.Media.Ocr.OcrEngine</c>
/// invoked directly through WinRT COM/ABI entry points (<c>api-ms-win-core-winrt-l1-1-0.dll</c>).
/// Keeps <c>Meloberry.Infrastructure</c> on pure <c>net10.0</c> with zero WinRT projection assemblies.
/// </summary>
public sealed class WindowsOcrAdapter : IPdfOcrEngine
{
    private static readonly Guid IidOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid IidSoftwareBitmapStatics = new("df0385db-672f-4a9d-806e-c2442f343e86");
    private static readonly Guid IidCryptoBufferStatics = new("320b7e22-3cb0-4cdf-8663-1d28910065eb");
    private static readonly Guid IidLanguageFactory = new("9b0252ac-0c27-44f8-b792-9793fb66c63e");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");

    private const int BitmapPixelFormatBgra8 = 87;
    private const int BitmapAlphaModeIgnore = 2;
    private const int AsyncStatusStarted = 0;
    private const int AsyncStatusCompleted = 1;

    private static readonly Lazy<bool> s_isAvailable = new(ProbeWindowsOcrAvailability);

    public bool IsAvailable => s_isAvailable.Value;
    public string EngineName => "windows-ocr";

    public Task<Result<PdfOcrResult>> RecognizeBitmapAsync(
        RenderedRgbBitmap bitmap,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(Result<PdfOcrResult>.Failure(
                new Error("Pdf.OcrUnavailable", "Windows local OCR is only available on Windows.", ErrorType.Failure)));

        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0 || bitmap.RgbPixels.Length < bitmap.Width * bitmap.Height * 3)
            return Task.FromResult(Result<PdfOcrResult>.Failure(
                new Error("Pdf.OcrInvalidBitmap", "Cannot run OCR on an empty bitmap.", ErrorType.Validation)));

        return Task.Run(() => RunOcrSync(bitmap, cancellationToken), cancellationToken);
    }

    private static bool ProbeWindowsOcrAvailability()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            InitWinRt();
            IntPtr engine = TryCreateOcrEngine();
            if (engine == IntPtr.Zero) return false;
            ComRelease(engine);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void InitWinRt()
    {
        int hr = RoInitialize(1); // RO_INIT_MULTITHREADED
        // S_OK (0), S_FALSE (1), or RPC_E_CHANGED_MODE (0x80010106) are all fine
        if (hr < 0 && hr != unchecked((int)0x80010106))
            Marshal.ThrowExceptionForHR(hr);
    }

    private static Result<PdfOcrResult> RunOcrSync(RenderedRgbBitmap bitmap, CancellationToken ct)
    {
        IntPtr ocrEngine = IntPtr.Zero;
        IntPtr cryptoStatics = IntPtr.Zero;
        IntPtr ibuffer = IntPtr.Zero;
        IntPtr bmpStatics = IntPtr.Zero;
        IntPtr softBmp = IntPtr.Zero;
        IntPtr asyncOp = IntPtr.Zero;
        IntPtr asyncInfo = IntPtr.Zero;
        IntPtr ocrResult = IntPtr.Zero;
        IntPtr linesVec = IntPtr.Zero;
        GCHandle bgraPin = default;

        try
        {
            InitWinRt();
            ocrEngine = TryCreateOcrEngine();
            if (ocrEngine == IntPtr.Zero)
                return new Error("Pdf.OcrUnavailable", "No Windows OCR language pack is installed.", ErrorType.Failure);

            // Convert RGB24 -> BGRA32 (Windows.Media.Ocr prefers Bgra8)
            int w = bitmap.Width;
            int h = bitmap.Height;
            var bgra = new byte[w * h * 4];
            var src = bitmap.RgbPixels;
            for (int i = 0, si = 0, di = 0; i < w * h; i++, si += 3, di += 4)
            {
                bgra[di] = src[si + 2];     // B
                bgra[di + 1] = src[si + 1]; // G
                bgra[di + 2] = src[si];     // R
                bgra[di + 3] = 255;         // A
            }

            cryptoStatics = GetActivationFactory("Windows.Security.Cryptography.CryptographicBuffer", IidCryptoBufferStatics);
            bgraPin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            var createBuf = GetVtableDelegate<CreateFromByteArrayDelegate>(cryptoStatics, 9);
            CheckHr(createBuf(cryptoStatics, (uint)bgra.Length, bgraPin.AddrOfPinnedObject(), out ibuffer), "CryptographicBuffer.CreateFromByteArray");

            bmpStatics = GetActivationFactory("Windows.Graphics.Imaging.SoftwareBitmap", IidSoftwareBitmapStatics);
            var createBmp = GetVtableDelegate<CreateCopyFromBufferAlphaDelegate>(bmpStatics, 10);
            CheckHr(createBmp(bmpStatics, ibuffer, BitmapPixelFormatBgra8, w, h, BitmapAlphaModeIgnore, out softBmp), "SoftwareBitmap.CreateCopyFromBuffer");

            var recognizeAsync = GetVtableDelegate<RecognizeAsyncDelegate>(ocrEngine, 6);
            CheckHr(recognizeAsync(ocrEngine, softBmp, out asyncOp), "OcrEngine.RecognizeAsync");

            asyncInfo = ComQueryInterface(asyncOp, IidAsyncInfo);
            var getStatus = GetVtableDelegate<GetAsyncStatusDelegate>(asyncInfo, 7);
            var deadline = Environment.TickCount64 + 15000;
            int status = AsyncStatusStarted;
            while (status == AsyncStatusStarted)
            {
                ct.ThrowIfCancellationRequested();
                CheckHr(getStatus(asyncInfo, out status), "IAsyncInfo.get_Status");
                if (status != AsyncStatusStarted) break;
                if (Environment.TickCount64 > deadline)
                    return new Error("Pdf.OcrTimeout", "Windows OCR timed out.", ErrorType.Failure);
                Thread.Sleep(5);
            }

            if (status != AsyncStatusCompleted)
                return new Error("Pdf.OcrFailed", $"Windows OCR did not complete (status={status}).", ErrorType.Failure);

            var getResults = GetVtableDelegate<GetOutPtrDelegate>(asyncOp, 8);
            CheckHr(getResults(asyncOp, out ocrResult), "IAsyncOperation<OcrResult>.GetResults");

            var getFullText = GetVtableDelegate<GetOutPtrDelegate>(ocrResult, 8);
            CheckHr(getFullText(ocrResult, out IntPtr fullTextHstr), "IOcrResult.get_Text");
            string fullText = ReadAndDeleteHString(fullTextHstr);

            var getLines = GetVtableDelegate<GetOutPtrDelegate>(ocrResult, 6);
            CheckHr(getLines(ocrResult, out linesVec), "IOcrResult.get_Lines");

            var getLinesSize = GetVtableDelegate<GetSizeDelegate>(linesVec, 7);
            var getLineAt = GetVtableDelegate<GetAtDelegate>(linesVec, 6);
            CheckHr(getLinesSize(linesVec, out uint lineCount), "Lines.get_Size");

            var parsedLines = new List<PdfOcrLine>((int)lineCount);
            for (uint li = 0; li < lineCount; li++)
            {
                IntPtr linePtr = IntPtr.Zero;
                IntPtr wordsVec = IntPtr.Zero;
                try
                {
                    CheckHr(getLineAt(linesVec, li, out linePtr), "Lines.GetAt");
                    var getLineText = GetVtableDelegate<GetOutPtrDelegate>(linePtr, 7);
                    CheckHr(getLineText(linePtr, out IntPtr lineHstr), "IOcrLine.get_Text");
                    string lineText = ReadAndDeleteHString(lineHstr);

                    var getWords = GetVtableDelegate<GetOutPtrDelegate>(linePtr, 6);
                    CheckHr(getWords(linePtr, out wordsVec), "IOcrLine.get_Words");

                    var getWordsSize = GetVtableDelegate<GetSizeDelegate>(wordsVec, 7);
                    var getWordAt = GetVtableDelegate<GetAtDelegate>(wordsVec, 6);
                    CheckHr(getWordsSize(wordsVec, out uint wordCount), "Words.get_Size");

                    var words = new List<PdfOcrWord>((int)wordCount);
                    double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
                    double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

                    for (uint wi = 0; wi < wordCount; wi++)
                    {
                        IntPtr wordPtr = IntPtr.Zero;
                        try
                        {
                            CheckHr(getWordAt(wordsVec, wi, out wordPtr), "Words.GetAt");
                            var getRect = GetVtableDelegate<GetBoundingRectDelegate>(wordPtr, 6);
                            CheckHr(getRect(wordPtr, out WinRtRect rect), "IOcrWord.get_BoundingRect");
                            var getWordText = GetVtableDelegate<GetOutPtrDelegate>(wordPtr, 7);
                            CheckHr(getWordText(wordPtr, out IntPtr wordHstr), "IOcrWord.get_Text");
                            string wordText = ReadAndDeleteHString(wordHstr);

                            double wx = Math.Clamp(rect.X, 0, w);
                            double wy = Math.Clamp(rect.Y, 0, h);
                            double ww = Math.Max(1.0, Math.Min(rect.Width, w - wx));
                            double wh = Math.Max(1.0, Math.Min(rect.Height, h - wy));

                            words.Add(new PdfOcrWord(wordText, new BoundingBox(wx, wy, ww, wh)));
                            if (wx < minX) minX = wx;
                            if (wy < minY) minY = wy;
                            if (wx + ww > maxX) maxX = wx + ww;
                            if (wy + wh > maxY) maxY = wy + wh;
                        }
                        finally
                        {
                            ComRelease(wordPtr);
                        }
                    }

                    var lineBox = double.IsFinite(minX)
                        ? new BoundingBox(minX, minY, Math.Max(1.0, maxX - minX), Math.Max(1.0, maxY - minY))
                        : new BoundingBox(0, 0, w, h);

                    if (!string.IsNullOrWhiteSpace(lineText))
                        parsedLines.Add(new PdfOcrLine(lineText.Trim(), lineBox, words));
                }
                finally
                {
                    ComRelease(wordsVec);
                    ComRelease(linePtr);
                }
            }

            double conf = parsedLines.Count > 0 ? 0.90 : 0.0;
            return new PdfOcrResult(fullText.Trim(), parsedLines, conf, "windows-ocr");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new Error("Pdf.OcrFailed", $"Windows OCR failed: {ex.Message}", ErrorType.Failure);
        }
        finally
        {
            ComRelease(linesVec);
            ComRelease(ocrResult);
            if (asyncInfo != IntPtr.Zero)
            {
                try { GetVtableDelegate<CloseAsyncDelegate>(asyncInfo, 10)(asyncInfo); } catch { }
                ComRelease(asyncInfo);
            }
            ComRelease(asyncOp);
            ComRelease(softBmp);
            ComRelease(bmpStatics);
            ComRelease(ibuffer);
            if (bgraPin.IsAllocated) bgraPin.Free();
            ComRelease(cryptoStatics);
            ComRelease(ocrEngine);
        }
    }

    private static IntPtr TryCreateOcrEngine()
    {
        IntPtr statics = IntPtr.Zero;
        IntPtr langFactory = IntPtr.Zero;
        IntPtr langObj = IntPtr.Zero;
        try
        {
            statics = GetActivationFactory("Windows.Media.Ocr.OcrEngine", IidOcrEngineStatics);
            var tryUserProfile = GetVtableDelegate<GetOutPtrDelegate>(statics, 10);
            int hr = tryUserProfile(statics, out IntPtr engine);
            if (hr >= 0 && engine != IntPtr.Zero)
                return engine;

            // Fallback explicitly to en-US if user profile languages don't match an installed OCR pack
            langFactory = GetActivationFactory("Windows.Globalization.Language", IidLanguageFactory);
            IntPtr hLang = CreateHString("en-US");
            try
            {
                var createLang = GetVtableDelegate<CreateLanguageDelegate>(langFactory, 6);
                if (createLang(langFactory, hLang, out langObj) >= 0 && langObj != IntPtr.Zero)
                {
                    var tryFromLang = GetVtableDelegate<TryCreateFromLanguageDelegate>(statics, 9);
                    if (tryFromLang(statics, langObj, out engine) >= 0 && engine != IntPtr.Zero)
                        return engine;
                }
            }
            finally
            {
                if (hLang != IntPtr.Zero) WindowsDeleteString(hLang);
            }

            return IntPtr.Zero;
        }
        finally
        {
            ComRelease(langObj);
            ComRelease(langFactory);
            ComRelease(statics);
        }
    }

    private static IntPtr GetActivationFactory(string className, Guid iid)
    {
        IntPtr hClass = CreateHString(className);
        try
        {
            int hr = RoGetActivationFactory(hClass, ref iid, out IntPtr factory);
            CheckHr(hr, $"RoGetActivationFactory({className})");
            return factory;
        }
        finally
        {
            if (hClass != IntPtr.Zero) WindowsDeleteString(hClass);
        }
    }

    private static IntPtr ComQueryInterface(IntPtr comPtr, Guid iid)
    {
        var qi = GetVtableDelegate<QueryInterfaceDelegate>(comPtr, 0);
        int hr = qi(comPtr, ref iid, out IntPtr result);
        CheckHr(hr, $"QueryInterface({iid})");
        return result;
    }

    private static void ComRelease(IntPtr comPtr)
    {
        if (comPtr == IntPtr.Zero) return;
        try
        {
            var rel = GetVtableDelegate<ReleaseDelegate>(comPtr, 2);
            rel(comPtr);
        }
        catch { }
    }

    private static T GetVtableDelegate<T>(IntPtr comPtr, int slotIndex) where T : Delegate
    {
        IntPtr vtable = Marshal.ReadIntPtr(comPtr);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtable, slotIndex * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
    }

    private static IntPtr CreateHString(string value)
    {
        int hr = WindowsCreateString(value, (uint)value.Length, out IntPtr hstr);
        CheckHr(hr, "WindowsCreateString");
        return hstr;
    }

    private static string ReadAndDeleteHString(IntPtr hstr)
    {
        if (hstr == IntPtr.Zero) return string.Empty;
        try
        {
            IntPtr raw = WindowsGetStringRawBuffer(hstr, out uint len);
            if (raw == IntPtr.Zero || len == 0) return string.Empty;
            return Marshal.PtrToStringUni(raw, (int)len) ?? string.Empty;
        }
        finally
        {
            WindowsDeleteString(hstr);
        }
    }

    private static void CheckHr(int hr, string context)
    {
        if (hr < 0)
            throw new COMException($"{context} failed with HRESULT 0x{hr:X8}.", hr);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRtRect
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDelegate(IntPtr thisPtr, ref Guid riid, out IntPtr ppvObject);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDelegate(IntPtr thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetOutPtrDelegate(IntPtr thisPtr, out IntPtr result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSizeDelegate(IntPtr thisPtr, out uint size);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAtDelegate(IntPtr thisPtr, uint index, out IntPtr item);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAsyncStatusDelegate(IntPtr thisPtr, out int status);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CloseAsyncDelegate(IntPtr thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateFromByteArrayDelegate(IntPtr thisPtr, uint length, IntPtr data, out IntPtr buffer);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateCopyFromBufferAlphaDelegate(IntPtr thisPtr, IntPtr source, int pixelFormat, int width, int height, int alphaMode, out IntPtr bitmap);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RecognizeAsyncDelegate(IntPtr thisPtr, IntPtr softwareBitmap, out IntPtr asyncOp);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBoundingRectDelegate(IntPtr thisPtr, out WinRtRect rect);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateLanguageDelegate(IntPtr thisPtr, IntPtr hstrTag, out IntPtr language);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int TryCreateFromLanguageDelegate(IntPtr thisPtr, IntPtr language, out IntPtr ocrEngine);

    [DllImport("api-ms-win-core-winrt-l1-1-0.dll", ExactSpelling = true)]
    private static extern int RoInitialize(int initType);

    [DllImport("api-ms-win-core-winrt-l1-1-0.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", ExactSpelling = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}
