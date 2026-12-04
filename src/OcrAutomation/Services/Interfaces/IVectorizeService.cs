using System.Drawing;
using OcrAutomation.Services;

namespace OcrAutomation.Services.Interfaces;

public interface IVectorizeService
{
    VectorizeResult Vectorize(Bitmap bitmap, string path, VectorFormat format, VectorizeOptions options);
}
