<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Title="Пресеты Zapret" Sub="Какой набор правил обхода работает для сайтов: выберите, двойной щелчок или правая кнопка открывают редактор">
      <Button Content="Новый" Command="{Binding Zapret.NewCmd}" Padding="16,7" Margin="0,0,8,0"/>
      <Button Content="Править" Command="{Binding Zapret.EditCmd}" IsEnabled="{Binding Zapret.HasSelected}" Padding="16,7" Margin="0,0,8,0"/>
      <Button Content="Удалить" Command="{Binding Zapret.DeleteCmd}" IsEnabled="{Binding Zapret.HasSelected}" Padding="16,7"/>
    </PageHeader>
    <Border Grid.Row="1" Style="{StaticResource Card}" Padding="2,6">
      <ListView x:Name="PresetList" ItemsSource="{Binding Zapret.Presets}" SelectedItem="{Binding Zapret.Selected, Mode=TwoWay}" SelectionMode="Single">
        <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="0"/><Setter Property="Padding" Value="14,0"/><Setter Property="Margin" Value="2,1"/></Style></ListView.ItemContainerStyle>
        <ListView.ItemTemplate><DataTemplate>
          <Grid Height="40" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="300"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Name}" FontWeight="SemiBold" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="1" Text="{Binding Sub}" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          </Grid>
        </DataTemplate></ListView.ItemTemplate>
      </ListView>
    </Border>
  </Grid>
</UserControl>
