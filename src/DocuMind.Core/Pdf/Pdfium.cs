using System.Runtime.InteropServices;

namespace DocuMind.Core.Pdf;

/// <summary>P/Invoke surface of PDFium. The library is not thread-safe: every call happens inside <see cref="Gate"/>.</summary>
internal static unsafe partial class Pdfium
{
    private const string Lib = "pdfium";
    public static readonly Lock Gate = new();

    static Pdfium() => FPDF_InitLibrary();

    [StructLayout(LayoutKind.Sequential)] public struct RectF { public float Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct SizeF { public float Width, Height; }
    [StructLayout(LayoutKind.Sequential)] public struct Matrix { public float A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)]
    public struct QuadPoints { public float X1, Y1, X2, Y2, X3, Y3, X4, Y4; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileAccess
    {
        public CULong Length;
        public delegate* unmanaged[Cdecl]<nint, CULong, byte*, CULong, int> GetBlock;
        public nint Param;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileWrite
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<FileWrite*, byte*, CULong, int> WriteBlock;
        public nint Param;
    }

    public const int BitmapBgra = 4;
    public const int RenderAnnotations = 0x01;
    public const int RenderPrinting = 0x800;
    public const int SaveRemoveSecurity = 3;

    public const int AnnotText = 1, AnnotHighlight = 9;

    [LibraryImport(Lib)] private static partial void FPDF_InitLibrary();
    [LibraryImport(Lib)] public static partial uint FPDF_GetLastError();
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint FPDF_LoadCustomDocument(FileAccess* access, string? password);
    [LibraryImport(Lib)] public static partial void FPDF_CloseDocument(nint doc);
    [LibraryImport(Lib)] public static partial nint FPDF_CreateNewDocument();
    [LibraryImport(Lib)] public static partial int FPDF_GetPageCount(nint doc);
    [LibraryImport(Lib)] public static partial CULong FPDF_GetDocPermissions(nint doc);
    [LibraryImport(Lib)] public static partial int FPDF_GetSecurityHandlerRevision(nint doc);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageSizeByIndexF(nint doc, int index, SizeF* size);
    [LibraryImport(Lib)] public static partial nint FPDF_LoadPage(nint doc, int index);
    [LibraryImport(Lib)] public static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageWidthF(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageHeightF(nint page);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageBoundingBox(nint page, RectF* rect);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetRotation(nint page);
    [LibraryImport(Lib)] public static partial void FPDFPage_SetRotation(nint page, int rotate);

    [LibraryImport(Lib)] public static partial nint FPDFBitmap_CreateEx(int w, int h, int format, void* scan0, int stride);
    [LibraryImport(Lib)] public static partial int FPDFBitmap_FillRect(nint bmp, int l, int t, int w, int h, CULong color);
    [LibraryImport(Lib)] public static partial void FPDFBitmap_Destroy(nint bmp);
    [LibraryImport(Lib)] public static partial void FPDF_RenderPageBitmap(nint bmp, nint page, int x, int y, int w, int h, int rotate, int flags);

    [LibraryImport(Lib)] public static partial nint FPDFText_LoadPage(nint page);
    [LibraryImport(Lib)] public static partial void FPDFText_ClosePage(nint text);
    [LibraryImport(Lib)] public static partial int FPDFText_CountChars(nint text);
    [LibraryImport(Lib)] public static partial uint FPDFText_GetUnicode(nint text, int index);
    [LibraryImport(Lib)] public static partial int FPDFText_GetLooseCharBox(nint text, int index, RectF* rect);

    [LibraryImport(Lib)] public static partial void FPDFPage_Delete(nint doc, int index);
    [LibraryImport(Lib)] public static partial int FPDF_ImportPagesByIndex(nint dest, nint src, int* indices, CULong length, int insertAt);
    [LibraryImport(Lib)] public static partial int FPDF_SaveAsCopy(nint doc, FileWrite* write, CULong flags);

    [LibraryImport(Lib)] public static partial nint FPDF_NewXObjectFromPage(nint dest, nint src, int index);
    [LibraryImport(Lib)] public static partial void FPDF_CloseXObject(nint xobject);
    [LibraryImport(Lib)] public static partial nint FPDF_NewFormObjectFromXObject(nint xobject);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_SetMatrix(nint obj, Matrix* m);
    [LibraryImport(Lib)] public static partial void FPDFPage_InsertObject(nint page, nint obj);
    [LibraryImport(Lib)] public static partial int FPDFPage_GenerateContent(nint page);

    [LibraryImport(Lib)] public static partial nint FPDFPage_CreateAnnot(nint page, int subtype);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetAnnotCount(nint page);
    [LibraryImport(Lib)] public static partial nint FPDFPage_GetAnnot(nint page, int index);
    [LibraryImport(Lib)] public static partial int FPDFPage_RemoveAnnot(nint page, int index);
    [LibraryImport(Lib)] public static partial void FPDFPage_CloseAnnot(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetSubtype(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetColor(nint annot, int type, uint r, uint g, uint b, uint a);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_AppendAttachmentPoints(nint annot, QuadPoints* q);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetRect(nint annot, RectF* rect);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetRect(nint annot, RectF* rect);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetFlags(nint annot, int flags);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial int FPDFAnnot_SetStringValue(nint annot, string key, char* value);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial CULong FPDFAnnot_GetStringValue(nint annot, string key, char* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetAP(nint annot, int mode, char* value);

}
