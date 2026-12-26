#include "export.h"

#include <iostream>
#include "include/core/SkBitmap.h"
#include "include/core/SkCanvas.h"
#include "include/core/SkImage.h"
#include "include/core/SkPaint.h"
#include "include/core/SkRect.h"
#include "include/core/SkStream.h"
#include "include/codec/SkCodec.h"
#include "include/core/SkCanvas.h"
#include "include/core/SkData.h"
#include "include/effects/SkImageFilters.h"
#include "include/core/SkPaint.h"
#include "include/effects/SkGradient.h"
#include "include/encode/SkJpegEncoder.h"
#include "include/encode/SkPngEncoder.h"


extern "C" {

// returns nullptr when the image cannot be decoded or has too many pixels (the Skia fork refuses it, see SkCodec.cpp);
// only the image header is read here, pixels are decoded later
QUEST_API SkImage *questpdf_skia_image_create_from_data(SkData *data) {
    auto image = SkImages::DeferredFromEncodedData(sk_ref_sp(data));
    return image.release();
}

QUEST_API void questpdf_skia_image_unref(SkImage *image) {
    image->unref();
}

// returns nullptr when the bitmap cannot be allocated (allocPixels would abort the process),
// or when the image cannot be decoded (the bitmap would stay empty)
QUEST_API SkBitmap *questpdf_skia_image_resize_conditionally(SkImage *image, int targetImageWidth, int targetImageHeight) {
    auto shouldScale = targetImageWidth < image->width() && targetImageHeight < image->height();

    if (shouldScale) {
        auto scaledBitmap = new SkBitmap();
        auto scaledImageInfo = SkImageInfo::Make(targetImageWidth, targetImageHeight, image->colorType(), image->alphaType(), image->refColorSpace());

        if (!scaledBitmap->tryAllocPixels(scaledImageInfo)) {
            delete scaledBitmap;
            return nullptr;
        }

        SkSamplingOptions samplingOptions(SkFilterMode::kLinear, SkMipmapMode::kLinear);

        if (!image->scalePixels(scaledBitmap->pixmap(), samplingOptions)) {
            delete scaledBitmap;
            return nullptr;
        }

        return scaledBitmap;
    } else {
        auto targetBitmap = new SkBitmap();

        if (!targetBitmap->tryAllocPixels(image->imageInfo())) {
            delete targetBitmap;
            return nullptr;
        }

        if (!image->readPixels(targetBitmap->pixmap(), 0, 0)) {
            delete targetBitmap;
            return nullptr;
        }

        return targetBitmap;
    }
}

QUEST_API SkImage *questpdf_skia_image_resize_and_compress(SkImage *image, int targetImageWidth, int targetImageHeight, int quality, bool downsample) {
    auto scaledBitmap = questpdf_skia_image_resize_conditionally(image, targetImageWidth, targetImageHeight);

    if (scaledBitmap == nullptr)
        return nullptr;

    if (image->isOpaque()) {
        SkJpegEncoder::Options encodingOptions;
        encodingOptions.fQuality = quality;
        encodingOptions.fDownsample = downsample ?  SkJpegEncoder::Downsample::k420 : SkJpegEncoder::Downsample::k444;

        SkDynamicMemoryWStream stream;
        SkJpegEncoder::Encode(&stream, scaledBitmap->pixmap(), encodingOptions);
        delete scaledBitmap;

        auto data = stream.detachAsData();
        return SkImages::DeferredFromEncodedData(data).release();
    } else {
        SkPngEncoder::Options encodingOptions;
        encodingOptions.fFilterFlags = SkPngEncoder::FilterFlag::kUp;
        encodingOptions.fZLibLevel = 3;

        SkDynamicMemoryWStream stream;
        SkPngEncoder::Encode(&stream, scaledBitmap->pixmap(), encodingOptions);
        delete scaledBitmap;

        auto data = stream.detachAsData();
        return SkImages::DeferredFromEncodedData(data).release();
    }
}

struct SkImageDetails {
    int width;
    int height;
    int encodedDataSize;
};

QUEST_API void questpdf_skia_image_get_details(SkImage *image, SkImageDetails* out_details) {
    SkImageDetails& details = *out_details;

    details.width = image->width();
    details.height = image->height();
    details.encodedDataSize = image->refEncodedData()->size();
}

QUEST_API const SkData *questpdf_skia_image_get_encoded_data(SkImage *image) {
    return image->refEncodedData().release();
}

QUEST_API SkImage *questpdf_skia_image_generate_placeholder(int imageWidth, int imageHeight, SkColor firstColor, SkColor secondColor) {
    // generate output
    SkBitmap bitmap;

    if (!bitmap.tryAllocN32Pixels(imageWidth, imageHeight))
        return nullptr;

    SkCanvas canvas(bitmap);

    // create vertical gradient
    SkPoint points[2] = {SkPoint::Make(0, 0), SkPoint::Make(imageWidth, imageHeight)};

    SkColor4f colors[] = {
        SkColor4f::FromColor(firstColor),
        SkColor4f::FromColor(secondColor)
    };

    const auto gradient = SkGradient({SkSpan(colors, 2), {}, SkTileMode::kClamp}, { });
    const auto shader = SkShaders::LinearGradient(points, gradient);

    // draw gradient
    SkPaint paint;
    paint.setAntiAlias(true);
    paint.setDither(true);
    paint.setShader(shader);
    canvas.drawRect(SkRect::MakeWH(imageWidth, imageHeight), paint);

    // compress image
    SkJpegEncoder::Options encodingOptions;
    encodingOptions.fQuality = 80;

    SkDynamicMemoryWStream stream;
    SkJpegEncoder::Encode(&stream, bitmap.pixmap(), encodingOptions);

    // return result
    auto data = stream.detachAsData();
    return SkImages::DeferredFromEncodedData(data).release();
}

}
