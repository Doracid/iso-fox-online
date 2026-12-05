using UnityEditor;
using UnityEngine;

// These atlases have pixel-exact frame widths (in particular, 120 = 3 x 40).
internal sealed class MarketPixelImport : AssetPostprocessor
{
    public override uint GetVersion() => 1;
    private void OnPreprocessTexture()
    {
        if (!assetPath.StartsWith("Assets/Resources/Market/", System.StringComparison.Ordinal)) return;
        var texture = (TextureImporter)assetImporter;
        texture.npotScale = TextureImporterNPOTScale.None;
        texture.mipmapEnabled = false;
        texture.filterMode = FilterMode.Point;
        texture.textureCompression = TextureImporterCompression.Uncompressed;
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.alphaIsTransparency = true;
    }
}
