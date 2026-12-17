using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Google.Protobuf;
using Itzamna.Itdl;
using SICOTAM.Mapping;
using SICOTAM.Models;
using SICOTAM.Persistence.Catalogs;
using SICOTAM.Protocol;

namespace SICOTAM.ViewModels;

public sealed partial class DrawingViewModel : ObservableObject
{
    private readonly ITacticalCatalogService _catalogService;
    private readonly IItdlController _itdlController;
    private readonly CopViewModel _copVm;

    private IReadOnlyList<TacticalCatalogItem> _trackIdentityItems = [];
    private IReadOnlyList<TacticalCatalogItem> _trackDimensionItems = [];
    private IReadOnlyList<TacticalCatalogItem> _trackClassItems = [];
    private IReadOnlyList<TacticalCatalogItem> _poiClassItems = [];
    private IReadOnlyList<TacticalCatalogItem> _aoiClassItems = [];
    private IReadOnlyList<TacticalCatalogItem> _aoiTypeItems = [];

    private readonly List<(double Lat, double Lon)> _aoiVertices = [];

    public ObservableCollection<string> TrackIdentityNames { get; } = [];
    public ObservableCollection<string> TrackDimensionNames { get; } = [];
    public ObservableCollection<string> TrackClassNames { get; } = [];
    public ObservableCollection<string> PoiClassNames { get; } = [];
    public ObservableCollection<string> AoiClassNames { get; } = [];

    public event Action<bool>? MapPickModeChanged;
    public event Action<AoiShapeKind, IReadOnlyList<(double Lat, double Lon)>, float>? DraftAoiChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTrackMode))]
    [NotifyPropertyChangedFor(nameof(IsPoiMode))]
    [NotifyPropertyChangedFor(nameof(IsAoiMode))]
    [NotifyPropertyChangedFor(nameof(IsPointMode))]
    [NotifyPropertyChangedFor(nameof(MapPickBannerText))]
    private DrawingObjectMode _activeMode = DrawingObjectMode.Track;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMultiPointPicking))]
    [NotifyPropertyChangedFor(nameof(MapPickBannerText))]
    private bool _isPickingMapPoint;

    [ObservableProperty]
    private string _statusMessage = "Marca un punto en el mapa o ingresa coordenadas WGS-84.";

    [ObservableProperty]
    private bool _hasError;

    // Coordenadas compartidas para TRAZA, POI, centro de CÍRCULO o vértice manual de AOI
    [ObservableProperty]
    private string _latitudeText = string.Empty;

    [ObservableProperty]
    private string _longitudeText = string.Empty;

    // Campos de TRAZA manual
    [ObservableProperty]
    private string _trackCallSign = string.Empty;

    [ObservableProperty]
    private int _selectedTrackIdentityIndex = -1;

    [ObservableProperty]
    private int _selectedTrackDimensionIndex = -1;

    [ObservableProperty]
    private int _selectedTrackClassIndex = -1;

    [ObservableProperty]
    private string _trackAltitudeText = "0";

    [ObservableProperty]
    private string _trackCourseText = "0";

    [ObservableProperty]
    private string _trackSpeedText = "0";

    [ObservableProperty]
    private string _trackDescription = string.Empty;

    // Campos de POI manual
    [ObservableProperty]
    private string _poiName = string.Empty;

    [ObservableProperty]
    private int _selectedPoiClassIndex = -1;

    [ObservableProperty]
    private string _poiAltitudeText = "0";

    [ObservableProperty]
    private string _poiDescription = string.Empty;

    // Campos de AOI manual (solo CÍRCULO, POLÍGONO, POLILÍNEA)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAoiCircleMode))]
    [NotifyPropertyChangedFor(nameof(IsAoiPolygonMode))]
    [NotifyPropertyChangedFor(nameof(IsAoiPolylineMode))]
    [NotifyPropertyChangedFor(nameof(IsAoiMultiPointMode))]
    [NotifyPropertyChangedFor(nameof(IsMultiPointPicking))]
    [NotifyPropertyChangedFor(nameof(AoiPickActionLabel))]
    [NotifyPropertyChangedFor(nameof(MapPickBannerText))]
    private AoiShapeKind _selectedAoiShape = AoiShapeKind.Circle;

    [ObservableProperty]
    private int _selectedAoiClassIndex = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AoiRadiusPreviewText))]
    private string _aoiRadiusKmText = "0.500";

    [ObservableProperty]
    private string _aoiMinAltText = "0";

    [ObservableProperty]
    private string _aoiMaxAltText = "0";

    [ObservableProperty]
    private string _aoiDescription = string.Empty;

    [ObservableProperty]
    private string _aoiManualVertexLatText = string.Empty;

    [ObservableProperty]
    private string _aoiManualVertexLonText = string.Empty;

    [ObservableProperty]
    private string _aoiVerticesSummary = "0 vértices marcados.";

    public bool IsTrackMode => ActiveMode == DrawingObjectMode.Track;
    public bool IsPoiMode => ActiveMode == DrawingObjectMode.Poi;
    public bool IsAoiMode => ActiveMode == DrawingObjectMode.Aoi;
    public bool IsPointMode => ActiveMode is DrawingObjectMode.Track or DrawingObjectMode.Poi;

    public bool IsAoiCircleMode => SelectedAoiShape == AoiShapeKind.Circle;
    public bool IsAoiPolygonMode => SelectedAoiShape == AoiShapeKind.Polygon;
    public bool IsAoiPolylineMode => SelectedAoiShape == AoiShapeKind.Polyline;
    public bool IsAoiMultiPointMode => SelectedAoiShape is AoiShapeKind.Polygon or AoiShapeKind.Polyline;

    public bool IsMultiPointPicking =>
        IsPickingMapPoint && ActiveMode == DrawingObjectMode.Aoi && IsAoiMultiPointMode;

    public string AoiPickActionLabel => SelectedAoiShape switch
    {
        AoiShapeKind.Polygon => "TRAZAR VÉRTICES EN EL MAPA (MÍN. 3)",
        AoiShapeKind.Polyline => "TRAZAR VÉRTICES EN EL MAPA (MÍN. 2)",
        _ => "MARCAR CENTRO EN EL MAPA"
    };

    public string AoiRadiusPreviewText
    {
        get
        {
            if (!TryParsePositiveFloat(AoiRadiusKmText, out float km))
                return "Ingresa km (ej. 1.0 = 1 km, 0.500 = 500 m, 0.01 = 10 m)";

            return km >= 1.0f
                ? $"Equivale a {km:0.###} km ({km * 1000f:0} m)"
                : $"Equivale a {km * 1000f:0.#} metros";
        }
    }

    public string MapPickBannerText => ActiveMode switch
    {
        DrawingObjectMode.Track => "TOCA EL MAPA PARA FIJAR POSICIÓN DE LA TRAZA",
        DrawingObjectMode.Poi => "TOCA EL MAPA PARA FIJAR POSICIÓN DEL POI",
        DrawingObjectMode.Aoi when SelectedAoiShape == AoiShapeKind.Circle =>
            "TOCA EL MAPA PARA FIJAR EL CENTRO DEL CÍRCULO",
        DrawingObjectMode.Aoi when SelectedAoiShape == AoiShapeKind.Polygon =>
            $"POLÍGONO: TOCA VÉRTICES ({_aoiVertices.Count} marcados | mín. 3)",
        DrawingObjectMode.Aoi when SelectedAoiShape == AoiShapeKind.Polyline =>
            $"POLILÍNEA: TOCA VÉRTICES ({_aoiVertices.Count} marcados | mín. 2)",
        _ => "TOCA EL MAPA PARA FIJAR COORDENADAS"
    };

    public DrawingViewModel(
        ITacticalCatalogService catalogService,
        IItdlController itdlController,
        CopViewModel copVm)
    {
        _catalogService = catalogService ?? throw new ArgumentNullException(nameof(catalogService));
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _copVm = copVm ?? throw new ArgumentNullException(nameof(copVm));
    }

    partial void OnAoiRadiusKmTextChanged(string value)
    {
        if (ActiveMode == DrawingObjectMode.Aoi && SelectedAoiShape == AoiShapeKind.Circle)
        {
            NotifyCirclePreviewIfValid();
        }
    }

    partial void OnLatitudeTextChanged(string value)
    {
        if (ActiveMode == DrawingObjectMode.Aoi && SelectedAoiShape == AoiShapeKind.Circle)
        {
            NotifyCirclePreviewIfValid();
        }
    }

    partial void OnLongitudeTextChanged(string value)
    {
        if (ActiveMode == DrawingObjectMode.Aoi && SelectedAoiShape == AoiShapeKind.Circle)
        {
            NotifyCirclePreviewIfValid();
        }
    }

    public void EnsureCatalogsLoaded()
    {
        if (!_catalogService.IsInitialized)
            return;

        _trackIdentityItems = _catalogService.GetItems(TacticalCatalogType.TrackIdentity);
        _trackDimensionItems = _catalogService.GetItems(TacticalCatalogType.DimencionBatalla);
        _trackClassItems = _catalogService.GetItems(TacticalCatalogType.ClassTrack);
        _poiClassItems = _catalogService.GetItems(TacticalCatalogType.ClassPoi);
        _aoiClassItems = _catalogService.GetItems(TacticalCatalogType.ClassAoi);
        _aoiTypeItems = _catalogService.GetItems(TacticalCatalogType.TypeAoi);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            FillCollection(TrackIdentityNames, _trackIdentityItems);
            FillCollection(TrackDimensionNames, _trackDimensionItems);
            FillCollection(TrackClassNames, _trackClassItems);
            FillCollection(PoiClassNames, _poiClassItems);
            FillCollection(AoiClassNames, _aoiClassItems);

            if (SelectedTrackIdentityIndex < 0 && _trackIdentityItems.Count > 0)
            {
                int idx = FindIndex(_trackIdentityItems, "HOSTIL");
                SelectedTrackIdentityIndex = idx >= 0 ? idx : 0;
            }

            if (SelectedTrackDimensionIndex < 0 && _trackDimensionItems.Count > 0)
            {
                int idx = FindIndex(_trackDimensionItems, "TIERRA");
                SelectedTrackDimensionIndex = idx >= 0 ? idx : 0;
            }

            if (SelectedTrackClassIndex < 0 && _trackClassItems.Count > 0)
            {
                int idx = FindIndex(_trackClassItems, "HOSTILE");
                SelectedTrackClassIndex = idx >= 0 ? idx : 0;
            }

            if (SelectedPoiClassIndex < 0 && _poiClassItems.Count > 0)
            {
                SelectedPoiClassIndex = 0;
            }

            if (SelectedAoiClassIndex < 0 && _aoiClassItems.Count > 0)
            {
                SelectedAoiClassIndex = 0;
            }
        });
    }

    public void ResetSessionState()
    {
        _aoiVertices.Clear();
        IsPickingMapPoint = false;
        HasError = false;
        AoiVerticesSummary = "0 vértices marcados.";
        StatusMessage = "Marca un punto en el mapa o ingresa coordenadas WGS-84.";
        DraftAoiChanged?.Invoke(SelectedAoiShape, Array.Empty<(double, double)>(), 0f);
    }

    public void ApplyPickedMapCoordinate(double latitude, double longitude)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (ActiveMode == DrawingObjectMode.Aoi && IsAoiMultiPointMode)
            {
                _aoiVertices.Add((latitude, longitude));
                UpdateAoiVerticesUi();
                HasError = false;
                StatusMessage = $"Vértice {_aoiVertices.Count} agregado ({latitude:F5}, {longitude:F5}).";
                NotifyDraftAoiPreview();
                return;
            }

            LatitudeText = latitude.ToString("F6", CultureInfo.InvariantCulture);
            LongitudeText = longitude.ToString("F6", CultureInfo.InvariantCulture);
            IsPickingMapPoint = false;
            HasError = false;
            StatusMessage = $"Coordenada fijada: {LatitudeText}, {LongitudeText}";

            if (ActiveMode == DrawingObjectMode.Aoi && SelectedAoiShape == AoiShapeKind.Circle)
            {
                NotifyCirclePreviewIfValid();
            }

            MapPickModeChanged?.Invoke(false);
        });
    }

    [RelayCommand]
    private void SelectMode(string? modeName)
    {
        if (!Enum.TryParse<DrawingObjectMode>(modeName, ignoreCase: true, out var target))
            return;

        ActiveMode = target;
        HasError = false;

        if (target == DrawingObjectMode.Aoi)
        {
            StatusMessage = SelectedAoiShape == AoiShapeKind.Circle
                ? "Define el centro del círculo y su radio en km (ej. 0.500 = 500 m)."
                : "Traza los vértices en el mapa o agrégalos manualmente.";
            NotifyDraftAoiPreview();
        }
        else
        {
            StatusMessage = "Marca un punto en el mapa o ingresa coordenadas WGS-84.";
            DraftAoiChanged?.Invoke(SelectedAoiShape, Array.Empty<(double, double)>(), 0f);
        }
    }

    [RelayCommand]
    private void SelectAoiShape(string? shapeName)
    {
        if (!Enum.TryParse<AoiShapeKind>(shapeName, ignoreCase: true, out var target))
            return;

        SelectedAoiShape = target;
        HasError = false;

        StatusMessage = target switch
        {
            AoiShapeKind.Circle => "Define el centro y el radio en km (1.0 = 1 km, 0.500 = 500 m).",
            AoiShapeKind.Polygon => "POLÍGONO: marca al menos 3 vértices en el mapa o manualmente.",
            AoiShapeKind.Polyline => "POLILÍNEA: marca al menos 2 vértices en el mapa o manualmente.",
            _ => string.Empty
        };

        UpdateAoiVerticesUi();
        NotifyDraftAoiPreview();
    }

    [RelayCommand]
    private void StartMapPointPick()
    {
        HasError = false;
        IsPickingMapPoint = true;
        if (ActiveMode == DrawingObjectMode.Aoi)
        {
            NotifyDraftAoiPreview();
        }
        MapPickModeChanged?.Invoke(true);
    }

    [RelayCommand]
    private void FinishMapPointPick()
    {
        if (!IsPickingMapPoint)
            return;

        IsPickingMapPoint = false;
        HasError = false;
        StatusMessage = _aoiVertices.Count > 0
            ? $"{_aoiVertices.Count} vértices listos. Completa clasificación y guarda la AOI."
            : "Trazado detenido sin vértices.";
        MapPickModeChanged?.Invoke(false);
    }

    [RelayCommand]
    private void CancelMapPointPick()
    {
        if (!IsPickingMapPoint)
            return;

        IsPickingMapPoint = false;
        MapPickModeChanged?.Invoke(false);
    }

    [RelayCommand]
    private void UndoLastAoiVertex()
    {
        if (_aoiVertices.Count == 0)
            return;

        _aoiVertices.RemoveAt(_aoiVertices.Count - 1);
        UpdateAoiVerticesUi();
        NotifyDraftAoiPreview();
    }

    [RelayCommand]
    private void ClearAoiVertices()
    {
        _aoiVertices.Clear();
        UpdateAoiVerticesUi();
        DraftAoiChanged?.Invoke(SelectedAoiShape, Array.Empty<(double, double)>(), 0f);
        HasError = false;
        StatusMessage = "Vértices limpiados.";
    }

    [RelayCommand]
    private void AddManualAoiVertex()
    {
        if (!TryParseLatLonStrings(AoiManualVertexLatText, AoiManualVertexLonText, out double lat, out double lon, out string err))
        {
            SetError(err);
            return;
        }

        _aoiVertices.Add((lat, lon));
        AoiManualVertexLatText = string.Empty;
        AoiManualVertexLonText = string.Empty;
        HasError = false;
        UpdateAoiVerticesUi();
        NotifyDraftAoiPreview();
        StatusMessage = $"Vértice {_aoiVertices.Count} agregado manualmente.";
    }

    [RelayCommand]
    private async Task SaveManualTrackAsync()
    {
        EnsureCatalogsLoaded();

        string callSign = TrackCallSign.Trim();
        if (string.IsNullOrWhiteSpace(callSign))
        {
            SetError("Ingresa un CallSign o distintivo para la traza.");
            return;
        }

        if (!TryParseCoordinates(out double lat, out double lon, out string coordErr))
        {
            SetError(coordErr);
            return;
        }

        if (SelectedTrackIdentityIndex < 0 || SelectedTrackIdentityIndex >= _trackIdentityItems.Count ||
            SelectedTrackDimensionIndex < 0 || SelectedTrackDimensionIndex >= _trackDimensionItems.Count ||
            SelectedTrackClassIndex < 0 || SelectedTrackClassIndex >= _trackClassItems.Count)
        {
            SetError("Selecciona Identidad, Dimensión y Clasificación desde el catálogo.");
            return;
        }

        if (!TryParseOptionalFloat(TrackAltitudeText, out float altitude) ||
            !TryParseOptionalFloat(TrackCourseText, out float course) ||
            !TryParseOptionalFloat(TrackSpeedText, out float speed))
        {
            SetError("Altitud, rumbo y velocidad deben ser valores numéricos válidos.");
            return;
        }

        course = ((course % 360f) + 360f) % 360f;
        speed = Math.Max(0f, speed);

        TacticalCatalogItem identityItem = _trackIdentityItems[SelectedTrackIdentityIndex];
        TacticalCatalogItem dimItem = _trackDimensionItems[SelectedTrackDimensionIndex];
        TacticalCatalogItem classItem = _trackClassItems[SelectedTrackClassIndex];

        byte[] sourceHash = ResolveManualSourceHash(TacticalCatalogType.FuenteTrack, "MANUAL TRACK");
        byte[] idBytes = TacticalIdGenerator.GenerateManualId(_itdlController.LocalNameCpa);

        var track = new TacticalTrack
        {
            IdTactico = ByteString.CopyFrom(idBytes),
            Mmsi = 0,
            TgtRepDesc = ByteString.CopyFrom(sourceHash),
            CatEuroCtl = 0,
            ClassTrack = ByteString.CopyFrom(classItem.HashBytes),
            IdentityTrack = ByteString.CopyFrom(identityItem.HashBytes),
            DimBatTrack = ByteString.CopyFrom(dimItem.HashBytes),
            Mod1Track = 0,
            Mod2Track = 0,
            Mod3Track = 0,
            LatTrack = (float)lat,
            LonTrack = (float)lon,
            AltitudTrack = altitude,
            CursoTrack = course,
            VelTrack = speed,
            CallSignTrack = callSign,
            DescTrack = TrackDescription.Trim()
        };

        bool saved = await _copVm.RegisterManualTrackAsync(track);
        if (!saved)
        {
            SetError("No se pudo guardar la traza. Verifica la sesión y catálogos.");
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            HasError = false;
            StatusMessage = $"Traza '{callSign}' guardada como MANUAL ({identityItem.Descripcion}).";
            TrackCallSign = string.Empty;
            TrackDescription = string.Empty;
            TrackAltitudeText = "0";
            TrackCourseText = "0";
            TrackSpeedText = "0";
            LatitudeText = string.Empty;
            LongitudeText = string.Empty;
        });
    }

    [RelayCommand]
    private async Task SaveManualPoiAsync()
    {
        EnsureCatalogsLoaded();

        string name = PoiName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetError("Ingresa un nombre para el POI.");
            return;
        }

        if (!TryParseCoordinates(out double lat, out double lon, out string coordErr))
        {
            SetError(coordErr);
            return;
        }

        if (SelectedPoiClassIndex < 0 || SelectedPoiClassIndex >= _poiClassItems.Count)
        {
            SetError("Selecciona una clasificación de POI desde el catálogo.");
            return;
        }

        if (!TryParseOptionalFloat(PoiAltitudeText, out float altitude))
        {
            SetError("La altitud debe ser un valor numérico válido.");
            return;
        }

        TacticalCatalogItem poiClassItem = _poiClassItems[SelectedPoiClassIndex];
        byte[] sourceHash = ResolveManualSourceHash(TacticalCatalogType.FuentePoiAoi, "MANUAL");
        byte[] idBytes = TacticalIdGenerator.GenerateManualId(_itdlController.LocalNameCpa);

        var poi = new PointOfInterest
        {
            IdTactico = ByteString.CopyFrom(idBytes),
            PoiName = name,
            PoiLatitude = (float)lat,
            PoiLongitude = (float)lon,
            PoiAltitude = altitude,
            PoiSource = ByteString.CopyFrom(sourceHash),
            PoiClass = ByteString.CopyFrom(poiClassItem.HashBytes),
            PoiDescription = PoiDescription.Trim()
        };

        bool saved = await _copVm.RegisterManualPoiAsync(poi);
        if (!saved)
        {
            SetError("No se pudo guardar el POI. Verifica la sesión y catálogos.");
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            HasError = false;
            StatusMessage = $"POI '{name}' guardado como MANUAL ({poiClassItem.Descripcion}).";
            PoiName = string.Empty;
            PoiDescription = string.Empty;
            PoiAltitudeText = "0";
            LatitudeText = string.Empty;
            LongitudeText = string.Empty;
        });
    }

    [RelayCommand]
    private async Task SaveManualAoiAsync()
    {
        EnsureCatalogsLoaded();

        if (SelectedAoiClassIndex < 0 || SelectedAoiClassIndex >= _aoiClassItems.Count)
        {
            SetError("Selecciona una clasificación de AOI desde el catálogo.");
            return;
        }

        TacticalCatalogItem? aoiTypeItem = ResolveAoiTypeCatalogItem(SelectedAoiShape);
        if (aoiTypeItem is null)
        {
            SetError("Tipo de geometría AOI no encontrado en catalogs.db.");
            return;
        }

        if (!TryParseOptionalFloat(AoiMinAltText, out float minAlt) ||
            !TryParseOptionalFloat(AoiMaxAltText, out float maxAlt))
        {
            SetError("Las altitudes mínima y máxima deben ser valores numéricos.");
            return;
        }

        if (maxAlt > 0 && minAlt > maxAlt)
        {
            SetError("La altitud mínima no puede ser mayor que la máxima.");
            return;
        }

        IReadOnlyList<(double Lat, double Lon)> geometryPoints;
        float radiusKm = 0f;

        if (SelectedAoiShape == AoiShapeKind.Circle)
        {
            if (!TryParseCoordinates(out double centerLat, out double centerLon, out string coordErr))
            {
                SetError(coordErr);
                return;
            }

            if (!TryParsePositiveFloat(AoiRadiusKmText, out radiusKm))
            {
                SetError("Ingresa un radio válido en km mayor a 0 (ej. 0.500 para 500 m, 0.01 para 10 m).");
                return;
            }

            geometryPoints = [(centerLat, centerLon)];
        }
        else
        {
            geometryPoints = _aoiVertices.ToArray();
        }

        byte[]? wkbBytes = WkbAoiEncoder.Encode(
            SelectedAoiShape,
            geometryPoints,
            out int pointsCount,
            out string wkbError);

        if (wkbBytes is null)
        {
            SetError(wkbError);
            return;
        }

        TacticalCatalogItem aoiClassItem = _aoiClassItems[SelectedAoiClassIndex];
        byte[] sourceHash = ResolveManualSourceHash(TacticalCatalogType.FuentePoiAoi, "MANUAL");
        byte[] idBytes = TacticalIdGenerator.GenerateManualId(_itdlController.LocalNameCpa);

        var aoi = new AreaOfInterest
        {
            IdTactico = ByteString.CopyFrom(idBytes),
            AoiPoints = pointsCount,
            AoiMinAlt = minAlt,
            AoiMaxAlt = maxAlt,
            AoiCoordPoligon = ByteString.CopyFrom(wkbBytes),
            Radius = radiusKm,
            AoiSource = ByteString.CopyFrom(sourceHash),
            AoiClass = ByteString.CopyFrom(aoiClassItem.HashBytes),
            AoiDescription = AoiDescription.Trim(),
            AoiAreaType = ByteString.CopyFrom(aoiTypeItem.HashBytes)
        };

        bool saved = await _copVm.RegisterManualAoiAsync(aoi);
        if (!saved)
        {
            SetError("No se pudo guardar la AOI. Verifica la sesión y los catálogos.");
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            _aoiVertices.Clear();
            UpdateAoiVerticesUi();
            DraftAoiChanged?.Invoke(SelectedAoiShape, Array.Empty<(double, double)>(), 0f);

            HasError = false;
            StatusMessage = $"AOI '{aoiClassItem.Descripcion}' ({aoiTypeItem.Descripcion}) guardada como MANUAL.";
            AoiDescription = string.Empty;
            AoiMinAltText = "0";
            AoiMaxAltText = "0";
            AoiManualVertexLatText = string.Empty;
            AoiManualVertexLonText = string.Empty;

            if (SelectedAoiShape == AoiShapeKind.Circle)
            {
                LatitudeText = string.Empty;
                LongitudeText = string.Empty;
            }
        });
    }

    private TacticalCatalogItem? ResolveAoiTypeCatalogItem(AoiShapeKind shape)
    {
        string targetName = shape switch
        {
            AoiShapeKind.Circle => "CIRCULO",
            AoiShapeKind.Polygon => "POLIGONO",
            AoiShapeKind.Polyline => "POLILINEA",
            _ => string.Empty
        };

        return _aoiTypeItems.FirstOrDefault(i =>
            string.Equals(i.Descripcion, targetName, StringComparison.OrdinalIgnoreCase));
    }

    private void UpdateAoiVerticesUi()
    {
        if (_aoiVertices.Count == 0)
        {
            AoiVerticesSummary = "0 vértices marcados.";
        }
        else
        {
            var last = _aoiVertices[^1];
            AoiVerticesSummary = $"{_aoiVertices.Count} vértices · Último: {last.Lat:F5}, {last.Lon:F5}";
        }

        OnPropertyChanged(nameof(MapPickBannerText));
    }

    private void NotifyDraftAoiPreview()
    {
        if (ActiveMode != DrawingObjectMode.Aoi)
        {
            DraftAoiChanged?.Invoke(SelectedAoiShape, Array.Empty<(double, double)>(), 0f);
            return;
        }

        if (SelectedAoiShape == AoiShapeKind.Circle)
        {
            NotifyCirclePreviewIfValid();
            return;
        }

        DraftAoiChanged?.Invoke(SelectedAoiShape, _aoiVertices.ToArray(), 0f);
    }

    private void NotifyCirclePreviewIfValid()
    {
        if (TryParseCoordinates(out double lat, out double lon, out _))
        {
            float radiusKm = TryParsePositiveFloat(AoiRadiusKmText, out float parsed) ? parsed : 0.5f;
            DraftAoiChanged?.Invoke(AoiShapeKind.Circle, [(lat, lon)], radiusKm);
        }
        else
        {
            DraftAoiChanged?.Invoke(AoiShapeKind.Circle, Array.Empty<(double, double)>(), 0f);
        }
    }

    private byte[] ResolveManualSourceHash(TacticalCatalogType catalogType, string description)
    {
        if (_catalogService.TryComputeHash(catalogType, description, out _, out byte[] digest, out _, out _))
            return digest;

        return _catalogService.GetItdlSourceHash();
    }

    private bool TryParseCoordinates(out double latitude, out double longitude, out string error) =>
        TryParseLatLonStrings(LatitudeText, LongitudeText, out latitude, out longitude, out error);

    private static bool TryParseLatLonStrings(
        string rawLat,
        string rawLon,
        out double latitude,
        out double longitude,
        out string error)
    {
        latitude = 0;
        longitude = 0;
        error = string.Empty;

        string latRaw = (rawLat ?? string.Empty).Trim().Replace(',', '.');
        string lonRaw = (rawLon ?? string.Empty).Trim().Replace(',', '.');

        if (!double.TryParse(latRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out latitude) ||
            !double.TryParse(lonRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out longitude))
        {
            error = "Coordenadas inválidas. Usa el botón de mapa o formato decimal (ej. 19.7425, -99.0152).";
            return false;
        }

        if (latitude is < -85.0511 or > 85.0511 || longitude is < -180.0 or > 180.0)
        {
            error = "Latitud debe estar entre -85 y 85, y Longitud entre -180 y 180.";
            return false;
        }

        return true;
    }

    private static bool TryParseOptionalFloat(string raw, out float value)
    {
        value = 0f;
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        return float.TryParse(raw.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParsePositiveFloat(string raw, out float value)
    {
        value = 0f;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        return float.TryParse(raw.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
               && !float.IsNaN(value)
               && !float.IsInfinity(value)
               && value > 0f;
    }

    private void SetError(string message)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            HasError = true;
            StatusMessage = message;
        });
    }

    private static void FillCollection(ObservableCollection<string> target, IReadOnlyList<TacticalCatalogItem> source)
    {
        if (target.Count == source.Count &&
            target.SequenceEqual(source.Select(s => s.Descripcion)))
        {
            return;
        }

        target.Clear();
        foreach (var item in source)
        {
            target.Add(item.Descripcion);
        }
    }

    private static int FindIndex(IReadOnlyList<TacticalCatalogItem> items, string description)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].Descripcion, description, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }
}