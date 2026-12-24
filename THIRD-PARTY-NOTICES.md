# Third-party notices

## Fluent UI System Icons

The icons in `src/MediaSorter.App/Styles/Icons.axaml` come from [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons).

```
MIT License

Copyright (c) 2020 Microsoft Corporation

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## GeoNames

The city list in `src/MediaSorter.Core/Places/cities.gz` is made from the [GeoNames](https://www.geonames.org/) files `cities1000.zip` and `admin1CodesASCII.txt`, licensed under [Creative Commons Attribution 4.0](https://creativecommons.org/licenses/by/4.0/).

Changes: small places are left out, districts are joined to their city, and repeated names get their region added. `tools/build_cities.py` makes the list.

## Face models

Both models come unchanged from [OpenCV Zoo](https://github.com/opencv/opencv_zoo) and are in `src/MediaSorter.Core/People/Weights`, together with their licences.

- `yunet.onnx` is `face_detection_yunet_2026may.onnx` by Shiqi Yu, [MIT License](src/MediaSorter.Core/People/Weights/LICENSE-yunet.txt).
- `sface.onnx` is `face_recognition_sface_2021dec.onnx` by Yaoyao Zhong, converted by Chengrui Wang, [Apache License 2.0](src/MediaSorter.Core/People/Weights/LICENSE-sface.txt).

The faces in `tests/MediaSorter.Core.Tests/Faces` are computer-generated and show nobody real.
