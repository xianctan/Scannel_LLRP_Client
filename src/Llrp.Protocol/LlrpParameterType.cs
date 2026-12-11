namespace Llrp.Protocol;

public enum LlrpParameterType : ushort
{
    GeneralDeviceCapabilities = 137,
    ReceiveSensitivityTableEntry = 139,
    PerAntennaAirProtocol = 140,
    GpioCapabilities = 141,
    LlrpCapabilities = 142,
    RegulatoryCapabilities = 143,
    UhfBandCapabilities = 144,
    TransmitPowerLevelTableEntry = 145,
    FrequencyInformation = 146,
    FrequencyHopTable = 147,
    FixedFrequencyTable = 148,
    RoSpec = 177,
    RoBoundarySpec = 178,
    RoSpecStartTrigger = 179,
    RoSpecStopTrigger = 182,
    AiSpec = 183,
    AiSpecStopTrigger = 184,
    InventoryParameterSpec = 186,
    AntennaProperties = 221,
    AntennaConfiguration = 222,
    RfTransmitter = 224,
    RoReportSpec = 237,
    TagReportContentSelector = 238,
    TagReportData = 240,
    EpcData = 241,
    LlrpStatus = 287,
    FieldError = 288,
    ParameterError = 289,
    UhfC1G2RfModeTable = 328,
    UhfC1G2RfModeTableEntry = 329,
    C1G2InventoryCommand = 330,
    C1G2RfControl = 335,
    C1G2SingulationControl = 336,
    C1G2TagInventoryStateAwareSingulationAction = 337,
    Custom = 1023
}


