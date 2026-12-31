using System;
using System.ComponentModel.DataAnnotations;

namespace CgmLink.Data;

public class DataServiceOptions
{
    [Required] public TimeSpan RunInterval { get; set; }
    [Required] public int DataAggregationAge { get; set; } = 30;
}